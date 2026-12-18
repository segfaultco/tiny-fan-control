using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace TinyFanControl.Persistence;

/// <summary>
/// Reads and writes small persisted files atomically: writes beside the target, flushes to disk, and retries the rename
/// while another process (antivirus, search indexer, backup tool) briefly holds the target open.
/// </summary>
internal static class StoreFile
{
    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);

    /// <summary>How long a replace is retried while another process holds the file open.</summary>
    private static readonly TimeSpan ReplaceRetryBudget = TimeSpan.FromSeconds(3);

    /// <summary>The file called <paramref name="fileName"/> in the folder of the file at <paramref name="path"/>.</summary>
    public static string NextTo(string path, string fileName) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, fileName);

    /// <summary>Reads the file at <paramref name="path"/>.</summary>
    /// <returns>
    /// <see langword="false"/> when there is no file. Otherwise <see langword="true"/>, with <paramref name="value"/>
    /// <see langword="null"/> when the file can't be read or doesn't hold a <typeparamref name="T"/>.
    /// </returns>
    public static bool TryRead<T>(string path, JsonTypeInfo<T> typeInfo, out T? value) where T : class
    {
        value = null;
        if (!File.Exists(path))
            return false;

        try
        {
            value = JsonSerializer.Deserialize(File.ReadAllBytes(path), typeInfo);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        return true;
    }

    /// <summary>
    /// Reads the file at <paramref name="path"/>, or returns <see langword="null"/> when there is no file. Throws
    /// <see cref="JsonException"/> when the file is empty, null, or malformed so callers can quarantine it.
    /// </summary>
    public static async Task<T?> ReadAsync<T>(string path, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(path))
            return null;

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken).ConfigureAwait(false)
            ?? throw new JsonException("There is nothing in it.");
    }

    /// <summary>Writes <paramref name="value"/> to <paramref name="path"/> via a flushed sibling file and retried rename.</summary>
    public static void Write<T>(string path, T value, JsonTypeInfo<T> typeInfo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, value, typeInfo);
            stream.Flush(flushToDisk: true);
        }

        ReplaceWithRetry(temporary, path);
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

    /// <summary>Renames <paramref name="source"/> over <paramref name="destination"/>, retrying while another process holds it open.</summary>
    public static void ReplaceWithRetry(string source, string destination)
    {
        var delay = TimeSpan.FromMilliseconds(20);
        var deadline = Stopwatch.GetTimestamp() + (long)(ReplaceRetryBudget.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception exception) when (IsTransientLock(exception) && Stopwatch.GetTimestamp() < deadline)
            {
            }

            Thread.Sleep(delay);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 250));
        }
    }

    /// <summary>Renames <paramref name="source"/> over <paramref name="destination"/> asynchronously, retrying while another process holds it open.</summary>
    public static async Task ReplaceWithRetryAsync(string source, string destination, CancellationToken cancellationToken = default)
    {
        var delay = TimeSpan.FromMilliseconds(20);
        var deadline = Stopwatch.GetTimestamp() + (long)(ReplaceRetryBudget.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception exception) when (IsTransientLock(exception) && Stopwatch.GetTimestamp() < deadline)
            {
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 250));
        }
    }

    private static bool IsTransientLock(Exception exception) => exception switch
    {
        UnauthorizedAccessException => true,
        IOException { HResult: ErrorSharingViolation or ErrorLockViolation } => true,
        _ => false,
    };
}
