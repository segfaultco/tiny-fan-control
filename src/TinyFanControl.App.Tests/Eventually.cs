using Xunit;

namespace TinyFanControl.App.Tests;

internal static class Eventually
{
    /// <summary>Waits for what a run in the background does, within five seconds.</summary>
    public static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "It didn't happen within five seconds.");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }
}
