using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TinyFanControl.Storage;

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
    /// <returns>
    /// <see langword="false"/> when there is no file. Otherwise <see langword="true"/>, with <paramref name="value"/>
    /// <see langword="null"/> when the file doesn't hold a <typeparamref name="T"/>.
    /// </returns>
    /// <exception cref="IOException">The file is there but couldn't be read, e.g. still held open: what it holds may be fine.</exception>
    /// <exception cref="UnauthorizedAccessException">The same, for want of permission.</exception>
    public static bool TryRead<T>(string path, JsonTypeInfo<T> typeInfo, out T? value) where T : class
    {
        value = null;
        if (!File.Exists(path))
            return false;

        byte[] content;
        try
        {
            content = Retry(() => File.ReadAllBytes(path), IsHeldOpen);
        }
        catch (FileNotFoundException)
        {
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize(content, typeInfo);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
        }

        return true;
    }

    /// <summary>
    /// Reads the file at <paramref name="path"/>, or returns <see langword="null"/> when there is no file. Throws
    /// <see cref="JsonException"/> when the file is empty, null, or malformed so callers can quarantine it, and
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it couldn't be read.
    /// </summary>
    public static async Task<T?> ReadAsync<T>(string path, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(path))
            return null;

        var content = await RetryAsync(() => File.ReadAllBytesAsync(path, cancellationToken), IsHeldOpen, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize(content, typeInfo) ?? throw new JsonException("There is nothing in it.");
    }

    /// <summary>Writes <paramref name="value"/> to <paramref name="path"/> via a flushed sibling file and retried rename.</summary>
    /// <remarks>Blocks while the file is held open; on a UI thread, use <see cref="WriteAsync"/>.</remarks>
    public static void Write<T>(string path, T value, JsonTypeInfo<T> typeInfo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, value, typeInfo);
            stream.Flush(flushToDisk: true);
        }

        Retry(() => Replace(temporary, path), exception => MayReplaceLater(exception, path));
    }

    /// <summary>Writes <paramref name="value"/> to <paramref name="path"/> asynchronously via a flushed sibling file and retried rename.</summary>
    public static async Task WriteAsync<T>(string path, T value, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, value, typeInfo, cancellationToken).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }

        await ReplaceWithRetryAsync(temporary, path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates a new file at <paramref name="path"/> and flushes it to disk; throws if the file already exists.</summary>
    public static void WriteNew<T>(string path, T value, JsonTypeInfo<T> typeInfo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, value, typeInfo);
        file.Flush(flushToDisk: true);
    }

    /// <summary>Renames <paramref name="source"/> over <paramref name="destination"/> asynchronously, retrying while another process holds it open.</summary>
    public static Task ReplaceWithRetryAsync(string source, string destination, CancellationToken cancellationToken = default) =>
        RetryAsync(() => Task.FromResult(Replace(source, destination)), exception => MayReplaceLater(exception, destination), cancellationToken);

    private static bool Replace(string source, string destination)
    {
        File.Move(source, destination, overwrite: true);
        return true;
    }

    private static T Retry<T>(Func<T> attempt, Func<Exception, bool> mayPass)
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

            Thread.Sleep(delay);
        }
    }

    private static async Task<T> RetryAsync<T>(Func<Task<T>> attempt, Func<Exception, bool> mayPass, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        for (var delay = FirstRetryDelay; ; delay = LongerThan(delay))
        {
            try
            {
                return await attempt().ConfigureAwait(false);
            }
            catch (Exception exception) when (Stopwatch.GetElapsedTime(started) < RetryBudget && mayPass(exception))
            {
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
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
