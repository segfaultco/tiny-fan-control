using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace TinyFanControl.Storage.Tests;

public sealed class StoreFileTests : IDisposable
{
    /// <summary>Well below how long a file that is held open is retried for.</summary>
    private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(2);

    private readonly string folder = Directory.CreateTempSubdirectory("tinyfancontrol-tests-").FullName;

    private string FilePath => Path.Combine(folder, "note.json");

    public void Dispose()
    {
        if (File.Exists(FilePath))
            File.SetAttributes(FilePath, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Read_WaitsForAFileThatIsBrieflyHeldOpen()
    {
        var token = TestContext.Current.CancellationToken;
        StoreFile.Write(FilePath, new Note("kept"), NoteContext.Default.Note);

        var released = HoldFor(TimeSpan.FromMilliseconds(300));
        Assert.True(StoreFile.TryRead(FilePath, NoteContext.Default.Note, out var note));
        Assert.Equal(new Note("kept"), note);
        await released;

        released = HoldFor(TimeSpan.FromMilliseconds(300));
        Assert.Equal(new Note("kept"), await StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, token));
        await released;
    }

    [Fact]
    public async Task Read_ThrowsForAFileThatStaysHeldOpen_RatherThanTakeItForMalformed()
    {
        var token = TestContext.Current.CancellationToken;
        StoreFile.Write(FilePath, new Note("kept"), NoteContext.Default.Note);
        using var holder = Hold();

        var reading = StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, token);
        Assert.Throws<IOException>(() => StoreFile.TryRead(FilePath, NoteContext.Default.Note, out _));
        await Assert.ThrowsAsync<IOException>(() => reading);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")] // only a byte order mark
    [InlineData("null")]
    [InlineData("{ \"text\": ")]
    public async Task Read_TellsAMalformedFileFromAMissingOne(string content)
    {
        var token = TestContext.Current.CancellationToken;
        Assert.False(StoreFile.TryRead(FilePath, NoteContext.Default.Note, out _));
        Assert.Null(await StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, token));

        File.WriteAllText(FilePath, content);

        Assert.True(StoreFile.TryRead(FilePath, NoteContext.Default.Note, out var note));
        Assert.Null(note);
        await Assert.ThrowsAsync<JsonException>(() => StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, token));
    }

    [Fact]
    public async Task Read_TakesAFileThatWasSavedWithAByteOrderMark()
    {
        File.WriteAllText(FilePath, """{ "text": "kept" }""", Encoding.UTF8); // writes the mark

        Assert.True(StoreFile.TryRead(FilePath, NoteContext.Default.Note, out var note));
        Assert.Equal(new Note("kept"), note);
        Assert.Equal(new Note("kept"), await StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Write_WaitsForAFileThatIsBrieflyHeldOpen()
    {
        var token = TestContext.Current.CancellationToken;
        StoreFile.Write(FilePath, new Note("old"), NoteContext.Default.Note);

        var released = HoldFor(TimeSpan.FromMilliseconds(300));
        StoreFile.Write(FilePath, new Note("new"), NoteContext.Default.Note);
        await released;

        released = HoldFor(TimeSpan.FromMilliseconds(300));
        await StoreFile.WriteAsync(FilePath, new Note("newer"), NoteContext.Default.Note, token);
        await released;

        Assert.Equal(new Note("newer"), await StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, token));
    }

    [Fact]
    public async Task Write_FailsAtOnceOnAReadOnlyFile()
    {
        var token = TestContext.Current.CancellationToken;
        StoreFile.Write(FilePath, new Note("kept"), NoteContext.Default.Note);
        File.SetAttributes(FilePath, FileAttributes.ReadOnly);

        var started = Stopwatch.GetTimestamp();
        Assert.Throws<UnauthorizedAccessException>(() => StoreFile.Write(FilePath, new Note("new"), NoteContext.Default.Note));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => StoreFile.WriteAsync(FilePath, new Note("new"), NoteContext.Default.Note, token));

        Assert.True(Stopwatch.GetElapsedTime(started) < AtOnce);
        Assert.Equal(new Note("kept"), await StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, token));
    }

    [Fact]
    public async Task ReadAndWrite_StopWaitingForAFileThatIsHeldOpenOnceCanceled()
    {
        StoreFile.Write(FilePath, new Note("kept"), NoteContext.Default.Note);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var started = Stopwatch.GetTimestamp();
        using (Hold())
        {
            var reading = StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, canceled.Token);
            var writing = StoreFile.WriteAsync(FilePath, new Note("new"), NoteContext.Default.Note, canceled.Token);
            canceled.CancelAfter(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writing);
        }

        Assert.True(Stopwatch.GetElapsedTime(started) < AtOnce);
        Assert.Equal(new Note("kept"), await StoreFile.ReadAsync(FilePath, NoteContext.Default.Note, TestContext.Current.CancellationToken));
    }

    private FileStream Hold() => new(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);

    private Task HoldFor(TimeSpan time)
    {
        var token = TestContext.Current.CancellationToken;
        var holder = Hold();
        return Task.Run(async () =>
        {
            await using (holder)
                await Task.Delay(time, token);
        }, token);
    }
}

internal sealed record Note(string Text);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Note))]
internal sealed partial class NoteContext : JsonSerializerContext;
