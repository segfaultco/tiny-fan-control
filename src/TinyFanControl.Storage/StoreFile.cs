using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TinyFanControl.Storage;

/// <summary>What a file holds: null when there is no file, <see cref="Malformed"/> when it doesn't hold a <typeparamref name="T"/>.</summary>
public union Stored<T>(T?, Malformed) where T : class;

/// <summary>There is a file, but it doesn't hold what it should.</summary>
public sealed class Malformed;

/// <summary>
/// Reads and writes small persisted files. A write goes beside the target, is flushed to disk and then renamed over it.
/// Both wait a little while another process (antivirus, search indexer, backup tool) briefly holds the file open.
/// </summary>
public static class StoreFile
{
    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);

    /// <summary>How long to retry while another process holds the file open.</summary>
    private static readonly TimeSpan RetryBudget = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan LongestRetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>The file called <paramref name="fileName"/> in the folder of the file at <paramref name="path"/>.</summary>
    public static string NextTo(string path, string fileName) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, fileName);

    /// <summary>Reads the file at <paramref name="path"/>.</summary>
    /// <exception cref="IOException">The file is there but couldn't be read, e.g. still held open: what it holds may be fine.</exception>
    /// <exception cref="UnauthorizedAccessException">The same, for want of permission.</exception>
    public static Stored<T> Read<T>(string path, JsonTypeInfo<T> typeInfo) where T : class
    {
        try
        {
            return ReadOrThrow(path, typeInfo, CancellationToken.None);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return new Malformed();
        }
    }

    /// <summary>
    /// Reads the file at <paramref name="path"/> on the thread pool, or returns <see langword="null"/> when there is no
    /// file. Throws <see cref="JsonException"/> when the file is empty, null, or malformed so callers can quarantine it, and
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it couldn't be read.
    /// </summary>
    public static Task<T?> ReadAsync<T>(string path, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default) where T : class =>
        Task.Run(() => ReadOrThrow(path, typeInfo, cancellationToken), cancellationToken);

    /// <summary>Writes <paramref name="value"/> to <paramref name="path"/> via a flushed sibling file and retried rename.</summary>
    /// <remarks>Blocks while the file is held open; on a UI thread, use <see cref="WriteAsync"/>.</remarks>
    public static void Write<T>(string path, T value, JsonTypeInfo<T> typeInfo) =>
        WriteAndReplace(path, value, typeInfo, CancellationToken.None);

    /// <summary>Does what <see cref="Write"/> does, on the thread pool.</summary>
    public static Task WriteAsync<T>(string path, T value, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default) =>
        Task.Run(() => WriteAndReplace(path, value, typeInfo, cancellationToken), cancellationToken);

    /// <summary>Creates a new file at <paramref name="path"/> and flushes it to disk; throws if the file already exists.</summary>
    public static void WriteNew<T>(string path, T value, JsonTypeInfo<T> typeInfo) =>
        WriteFlushed(path, FileMode.CreateNew, value, typeInfo);

    /// <summary>
    /// Renames <paramref name="source"/> over <paramref name="destination"/> on the thread pool, retrying while another
    /// process holds it open.
    /// </summary>
    public static Task ReplaceAsync(string source, string destination, CancellationToken cancellationToken = default) =>
        Task.Run(() => Replace(source, destination, cancellationToken), cancellationToken);

    private static T? ReadOrThrow<T>(string path, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken) where T : class
    {
        if (!File.Exists(path))
            return null;

        byte[] content;
        try
        {
            content = Retry(() => File.ReadAllBytes(path), IsHeldOpen, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        // Some editors, and Windows PowerShell's utf8, put a byte order mark first. The serializer skips it only in a stream.
        ReadOnlySpan<byte> json = content;
        if (json.StartsWith(Encoding.UTF8.Preamble))
            json = json[Encoding.UTF8.Preamble.Length..];

        return JsonSerializer.Deserialize(json, typeInfo) ?? throw new JsonException("There is nothing in it.");
    }

    private static void WriteAndReplace<T>(string path, T value, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp";
        WriteFlushed(temporary, FileMode.Create, value, typeInfo);
        Replace(temporary, path, cancellationToken);
    }

    private static void WriteFlushed<T>(string path, FileMode mode, T value, JsonTypeInfo<T> typeInfo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = new FileStream(path, mode, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, value, typeInfo);
        file.Flush(flushToDisk: true);
    }

    private static void Replace(string source, string destination, CancellationToken cancellationToken) =>
        Retry(
            () =>
            {
                File.Move(source, destination, overwrite: true);
                return true;
            },
            exception => MayReplaceLater(exception, destination),
            cancellationToken);

    private static T Retry<T>(Func<T> attempt, Func<Exception, bool> mayPass, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        for (var delay = FirstRetryDelay; ; delay = LongerThan(delay))
        {
            try
            {
                return attempt();
            }
            catch (Exception exception) when (Stopwatch.GetElapsedTime(started) < RetryBudget && mayPass(exception))
            {
            }

            // Cancelable, because a service that stops hands the fans back only once a client's save is over.
            cancellationToken.WaitHandle.WaitOne(delay);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static TimeSpan LongerThan(TimeSpan delay) => delay * 2 < LongestRetryDelay ? delay * 2 : LongestRetryDelay;

    private static bool IsHeldOpen(Exception exception) =>
        exception is IOException { HResult: ErrorSharingViolation or ErrorLockViolation };

    /// <summary>
    /// Windows denies access to replace a file that is held open, as it does for one that may never be replaced. Of those,
    /// a read-only file and a folder can be told apart.
    /// </summary>
    private static bool MayReplaceLater(Exception exception, string destination) =>
        IsHeldOpen(exception) || (exception is UnauthorizedAccessException && !IsReadOnlyOrFolder(destination));

    private static bool IsReadOnlyOrFolder(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.Directory)) != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
