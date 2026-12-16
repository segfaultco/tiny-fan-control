using System.Diagnostics;
using System.Text.Json;

namespace TinyFanControl.Hardware.Platform;

/// <summary>
/// A small JSON file a backend keeps in the service's data folder, written so that a crash or a power loss leaves the old
/// file or the new one whole, never half of one.
/// </summary>
public static class JsonFile
{
    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);

    /// <summary>How long a replace is retried while another process holds the file open.</summary>
    private static readonly TimeSpan ReplaceRetryBudget = TimeSpan.FromSeconds(3);

    /// <summary>Web casing, indented for people who look, and a missing required value fails the read.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>The file called <paramref name="fileName"/> in the folder of the file at <paramref name="path"/>.</summary>
    public static string NextTo(string path, string fileName) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, fileName);

    /// <summary>Reads the file at <paramref name="path"/>.</summary>
    /// <returns>
    /// <see langword="false"/> when there is no file. Otherwise <see langword="true"/>, with <paramref name="value"/>
    /// <see langword="null"/> when the file can't be read or doesn't hold a <typeparamref name="T"/>.
    /// </returns>
    public static bool TryRead<T>(string path, out T? value) where T : class
    {
        value = null;
        if (!File.Exists(path))
            return false;

        try
        {
            value = JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        return true;
    }

    /// <summary>
    /// Writes <paramref name="value"/> to <paramref name="path"/>: to a file beside it first, flushed to the disk, which then
    /// replaces it.
    /// </summary>
    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, value, Options);
            stream.Flush(flushToDisk: true);
        }

        ReplaceWithRetry(temporary, path);
    }

    /// <summary>
    /// Renames <paramref name="source"/> over <paramref name="destination"/>, retrying while another process holds it open:
    /// antivirus, the search indexer and backup tools open a fresh file for a few milliseconds to scan it.
    /// </summary>
    private static void ReplaceWithRetry(string source, string destination)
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

    private static bool IsTransientLock(Exception exception) => exception switch
    {
        UnauthorizedAccessException => true,
        IOException { HResult: ErrorSharingViolation or ErrorLockViolation } => true,
        _ => false,
    };
}
