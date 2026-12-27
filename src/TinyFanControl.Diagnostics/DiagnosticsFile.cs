using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TinyFanControl.Ipc;

namespace TinyFanControl.Diagnostics;

/// <param name="Recording">For how long to record what the service reports, for a problem that shows over time.</param>
/// <param name="IncludeDumps">Whether to include crash dumps. They hold what was in memory, so they can't be cleaned of personal data.</param>
public sealed record DiagnosticsOptions(TimeSpan Recording = default, bool IncludeDumps = false);

/// <param name="DumpCount">How many crash dumps there are on this machine, whether or not they were included.</param>
public sealed record SavedDiagnostics(string Path, int DumpCount);

/// <summary>
/// Collects what it takes to diagnose a problem on this machine into a zip of text files, for the user to look through
/// and send.
/// </summary>
/// <remarks>
/// Windows keeps all of it already: the event log has what the service logged and how anything crashed. So TinyFanControl
/// writes no log of its own, and this is loaded and costs something only while it runs. Whatever can't be read, such as
/// a service that isn't running, leaves its error in its file instead.
/// </remarks>
public static class DiagnosticsFile
{
    /// <summary>The service reads the hardware this often.</summary>
    private static readonly TimeSpan RecordingInterval = TimeSpan.FromSeconds(2);

    /// <summary>A new file on the desktop.</summary>
    public static string NewPath() => Desktop.NewFile("diagnostics", ".zip");

    /// <param name="path">The zip to write. One that is there is replaced.</param>
    /// <param name="client">The service.</param>
    /// <param name="options">What to collect.</param>
    /// <param name="cancellationToken">Ends it without leaving a file.</param>
    public static Task<SavedDiagnostics> SaveAsync(string path, IDaemonClient client, DiagnosticsOptions options, CancellationToken cancellationToken) =>
        // Not on the caller's thread, which may be the window's: Windows' events are read without waiting.
        Task.Run(() => SaveAsync(path, client, options, DiagnosticsFolders.OfThisInstall(), cancellationToken), cancellationToken);

    internal static async Task<SavedDiagnostics> SaveAsync(
        string path,
        IDaemonClient client,
        DiagnosticsOptions options,
        DiagnosticsFolders folders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);

        path = Path.GetFullPath(path);
        var redactor = Redactor.ForThisUser();
        var dumps = folders.Dumps();

        // Not in the try: a file that can't be replaced, such as one another program has open, must not be deleted either.
        var created = File.Create(path);
        try
        {
            await using var file = created;
            await using var zip = new ZipArchive(file, ZipArchiveMode.Create);

            await AddAsync("snapshot.json", async () =>
                JsonSerializer.Serialize(await client.GetSnapshotAsync(cancellationToken).ConfigureAwait(false), SnapshotJson.Indented.CurrentSnapshotMessage));
            await AddAsync("service.txt", () => client.GetDiagnosticsAsync(cancellationToken));
            await AddAsync("machine.txt", () => Machine.DescribeAsync(dumps, cancellationToken));
            await AddAsync("events-application.txt", () => Task.FromResult(WindowsEvents.OfTinyFanControl(cancellationToken)));
            await AddAsync("events-system.txt", () => Task.FromResult(WindowsEvents.OfServicesAndSleep(cancellationToken)));

            foreach (var (name, source) in folders.Files())
                await AddAsync(name, () => File.ReadAllTextAsync(source, cancellationToken));

            if (options.Recording > TimeSpan.Zero)
                await AddAsync("recording.jsonl", () => RecordAsync(client, options.Recording, cancellationToken));

            foreach (var dump in options.IncludeDumps ? dumps : [])
                await AddDumpAsync(zip, dump, cancellationToken).ConfigureAwait(false);

            async Task AddAsync(string name, Func<Task<string>> read)
            {
                string text;
                try
                {
                    text = await read().ConfigureAwait(false);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    text = exception.ToString();
                }

                await using var writer = new StreamWriter(await zip.CreateEntry(name).OpenAsync(cancellationToken).ConfigureAwait(false));
                await writer.WriteAsync(redactor.Redact(text)).ConfigureAwait(false);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        return new SavedDiagnostics(path, dumps.Length);
    }

    /// <summary>One snapshot a line, with when it was taken. One the service doesn't give has the reason instead.</summary>
    private static async Task<string> RecordAsync(IDaemonClient client, TimeSpan duration, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        for (var end = DateTime.UtcNow + duration; DateTime.UtcNow < end;)
        {
            RecordedSnapshot recorded;
            try
            {
                recorded = new(DateTime.UtcNow, await client.GetSnapshotAsync(cancellationToken).ConfigureAwait(false), null);
            }
            catch (DaemonException exception)
            {
                recorded = new(DateTime.UtcNow, null, exception.Message);
            }

            text.AppendLine(JsonSerializer.Serialize(recorded, SnapshotJson.Default.RecordedSnapshot));
            await Task.Delay(RecordingInterval, cancellationToken).ConfigureAwait(false);
        }

        return text.ToString();
    }

    private static async Task AddDumpAsync(ZipArchive zip, FileInfo dump, CancellationToken cancellationToken)
    {
        await using var entry = await zip.CreateEntry($"dumps/{dump.Name}").OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var source = dump.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await source.CopyToAsync(entry, cancellationToken).ConfigureAwait(false);
    }
}
