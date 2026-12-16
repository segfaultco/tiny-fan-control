using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Core.Tests;

public sealed class FirmwareCurveControllerTests
{
    private static FirmwareCurveShape FiveSteps(int minPercent = 20, int maxPercent = 100) =>
        new([40f, 50f, 60f, 70f, 80f], minPercent, maxPercent);

    private static FanCurve CurveFrom(params (float TemperatureC, int Percentage)[] points) =>
        new("curve", new TemperatureSensor("sensor"), [], points);

    [Theory]
    [InlineData(new float[] { 40f })]
    [InlineData(new float[] { 40f, 40f })]
    [InlineData(new float[] { 50f, 40f })]
    public void Shape_ThrowsWhenStepsAreFewerThanTwoOrNotRising(float[] steps)
    {
        Assert.Throws<ArgumentException>(() => new FirmwareCurveShape(steps));
    }

    [Fact]
    public void Shape_ThrowsWhenTheLimitsAreOutOfOrder()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FirmwareCurveShape([40f, 50f], 60, 50));
    }

    [Theory]
    [InlineData(new int[] { 20, 30 })]
    [InlineData(new int[] { 20, 30, 20 })]
    [InlineData(new int[] { 20, 30, 95 })]
    public void Shape_ThrowsWhenTheMinimumsDoNotFitTheSteps(int[] minimums)
    {
        Assert.Throws<ArgumentException>(() => new FirmwareCurveShape([40f, 50f, 60f], maxPercent: 90) { MinPercents = minimums });
    }

    [Fact]
    public void Resample_EvaluatesTheCurveAtEachStep()
    {
        var shape = FiveSteps();

        var table = shape.Resample(CurveFrom((40f, 20), (80f, 100)));

        Assert.Equal(new FirmwareCurveTable([20, 40, 60, 80, 100]), table);
    }

    [Fact]
    public void Resample_ClampsToTheShapeLimits()
    {
        var shape = FiveSteps(minPercent: 30, maxPercent: 90);

        var table = shape.Resample(CurveFrom((40f, 0), (80f, 100)));

        Assert.Equal(new FirmwareCurveTable([30, 30, 50, 75, 90]), table);
    }

    [Fact]
    public void Resample_KeepsEachStepAboveItsOwnMinimum()
    {
        var shape = new FirmwareCurveShape([40f, 50f, 60f]) { MinPercents = [10, 30, 70] };

        var table = shape.Resample(CurveFrom((40f, 0), (50f, 50), (60f, 60)));

        Assert.Equal(new FirmwareCurveTable([10, 50, 70]), table);
    }

    [Fact]
    public void Resample_NeverFallsAsTheTemperatureRises()
    {
        var shape = FiveSteps();

        var table = shape.Resample(CurveFrom((40f, 30), (55f, 80), (70f, 40), (80f, 50)));

        Assert.Equal(new FirmwareCurveTable([30, 63, 67, 67, 67]), table);
    }

    [Fact]
    public void Resample_RoundsToWholePercent()
    {
        var shape = new FirmwareCurveShape([40f, 60f]);

        var table = shape.Resample(CurveFrom((40f, 20), (80f, 21)));

        Assert.Equal(new FirmwareCurveTable([20, 21]), table);
    }

    [Fact]
    public void Table_EqualsATableWithTheSameOutputs()
    {
        var first = new FirmwareCurveTable([20, 40]);
        var second = new FirmwareCurveTable([20, 40]);

        Assert.True(first.Equals(second));
    }

    [Theory]
    [InlineData(new int[] { 40, 20 })]
    [InlineData(new int[] { 20, 41 })]
    public void Table_DoesNotEqualATableWithOtherOutputs(int[] percentages)
    {
        var table = new FirmwareCurveTable([20, 40]);

        Assert.False(table.Equals(new FirmwareCurveTable(percentages)));
    }

    [Fact]
    public void Table_HasTheSameHashCodeAsAnEqualTable()
    {
        var first = new FirmwareCurveTable([20, 40]);
        var second = new FirmwareCurveTable([20, 40]);

        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public async Task UploadAsync_ThrowsUntilAcquired()
    {
        var uploadCalls = 0;
        var controller = new FirmwareCurveController("curve-1", FiveSteps())
        {
            UploadHandler = (_, _) =>
            {
                uploadCalls++;
                return Task.CompletedTask;
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.UploadAsync(new FirmwareCurveTable([20, 40, 60, 80, 100]), TestContext.Current.CancellationToken));

        Assert.Equal(0, uploadCalls);
    }

    [Theory]
    [InlineData(new int[] { 20, 40, 60, 80 })]
    [InlineData(new int[] { 10, 40, 60, 80, 100 })]
    [InlineData(new int[] { 20, 60, 40, 80, 100 })]
    public async Task UploadAsync_ThrowsForATableThatDoesNotFitTheShape(int[] percentages)
    {
        var controller = new FirmwareCurveController("curve-1", FiveSteps())
        {
            UploadHandler = (_, _) => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            controller.UploadAsync(new FirmwareCurveTable(percentages), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UploadAsync_RemembersTheTableWhenTheReadBackMatches()
    {
        var table = new FirmwareCurveTable([20, 40, 60, 80, 100]);
        var controller = new FirmwareCurveController("curve-1", FiveSteps())
        {
            UploadHandler = (_, _) => Task.CompletedTask,
            ReadBackHandler = _ => ValueTask.FromResult(new FirmwareCurveTable([20, 40, 60, 80, 100]))
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await controller.UploadAsync(table, TestContext.Current.CancellationToken);

        Assert.Equal(table, controller.UploadedTable);
    }

    [Fact]
    public async Task UploadAsync_ThrowsWhenTheFirmwareRunsAnotherTable()
    {
        var controller = new FirmwareCurveController("curve-1", FiveSteps())
        {
            UploadHandler = (_, _) => Task.CompletedTask,
            ReadBackHandler = _ => ValueTask.FromResult(new FirmwareCurveTable([20, 20, 20, 20, 20]))
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.UploadAsync(new FirmwareCurveTable([20, 40, 60, 80, 100]), TestContext.Current.CancellationToken));

        Assert.Null(controller.UploadedTable);
    }

    [Fact]
    public async Task UploadAsync_TrustsTheUploadWhenTheHardwareCannotReadBack()
    {
        var table = new FirmwareCurveTable([20, 40, 60, 80, 100]);
        var controller = new FirmwareCurveController("curve-1", FiveSteps())
        {
            UploadHandler = (_, _) => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await controller.UploadAsync(table, TestContext.Current.CancellationToken);

        Assert.Equal(table, controller.UploadedTable);
    }

    [Fact]
    public async Task ReleaseAsync_ForgetsTheTable()
    {
        var controller = new FirmwareCurveController("curve-1", FiveSteps())
        {
            UploadHandler = (_, _) => Task.CompletedTask,
            ReleaseHandler = _ => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);
        await controller.UploadAsync(new FirmwareCurveTable([20, 40, 60, 80, 100]), TestContext.Current.CancellationToken);

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Null(controller.UploadedTable);
        Assert.False(controller.IsAcquired);
    }

    [Fact]
    public async Task ReleaseAsync_UploadsAFlatMaximumTableWhenTheHardwareHasNoAutomaticMode()
    {
        FirmwareCurveTable? uploadedTable = null;
        var controller = new FirmwareCurveController("curve-1", FiveSteps())
        {
            UploadHandler = (table, _) =>
            {
                uploadedTable = table;
                return Task.CompletedTask;
            }
        };

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new FirmwareCurveTable([100, 100, 100, 100, 100]), uploadedTable);
    }
}
