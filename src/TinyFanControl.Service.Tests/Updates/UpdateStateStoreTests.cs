using TinyFanControl.Persistence;
using TinyFanControl.Update;
using Xunit;

namespace TinyFanControl.Service.Tests.Updates;

public sealed class UpdateStateStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "tinyfancontrol-tests", Guid.NewGuid().ToString("N"));
    private readonly UpdateStateStore store;

    public UpdateStateStoreTests() => store = new UpdateStateStore(FilePath);

    private string FilePath => Path.Combine(folder, "update-state.json");

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void KeepsWhatItSaved()
    {
        store.Persist(new UpdateState());
        store.Persist(new UpdateState(false, new Version(1, 3, 0), ["S-1-5-21-1", "S-1-5-21-2"]));

        var state = new UpdateStateStore(FilePath).Rehydrate();

        Assert.Equal((false, new Version(1, 3, 0)), (state.AutomaticChecks, state.Target));
        Assert.Equal(["S-1-5-21-1", "S-1-5-21-2"], state.ReopenFor);
        Assert.Equal([FilePath], Directory.GetFiles(folder));
    }

    [Fact]
    public void ChecksAreAutomaticUntilSomeoneTurnsThemOff() => Assert.Equal(new UpdateState(), store.Rehydrate());

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{ \"automaticChecks\": ")]
    [InlineData("{ \"target\": \"the last one\" }")]
    public void StartsOverWhenItCanNotReadTheFile(string content)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, content);

        Assert.Equal(new UpdateState(), store.Rehydrate());
    }
}
