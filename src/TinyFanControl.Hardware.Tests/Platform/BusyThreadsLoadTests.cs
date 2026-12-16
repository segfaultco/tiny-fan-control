using System.Diagnostics;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Platform;

public sealed class BusyThreadsLoadTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Start_PutsEveryLogicalProcessorToWork()
    {
        using var running = Assert.IsType<BusyThreadsLoad.Running>(new BusyThreadsLoad().Start());

        Assert.Equal(Environment.ProcessorCount, running.Workers);
        await UntilAsync(() => Enumerable.Range(0, running.Workers).All(worker => running.RoundsOf(worker) > 0));
    }

    [Fact]
    public async Task Dispose_StopsEveryThreadPromptly()
    {
        var running = Assert.IsType<BusyThreadsLoad.Running>(new BusyThreadsLoad(4).Start());
        await UntilAsync(() => Enumerable.Range(0, running.Workers).All(worker => running.RoundsOf(worker) > 0));

        var stopping = Stopwatch.StartNew();
        running.Dispose();
        stopping.Stop();

        Assert.True(running.IsStopped);
        Assert.True(stopping.Elapsed < TimeSpan.FromSeconds(1), $"Stopping took {stopping.Elapsed}.");
        var rounds = Enumerable.Range(0, running.Workers).Select(running.RoundsOf).ToArray();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(rounds, Enumerable.Range(0, running.Workers).Select(running.RoundsOf));
    }

    [Fact]
    public void Dispose_CanBeCalledTwice()
    {
        var running = new BusyThreadsLoad(1).Start();

        running.Dispose();
        running.Dispose();
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < Patience, "The load's threads didn't all work in time.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
