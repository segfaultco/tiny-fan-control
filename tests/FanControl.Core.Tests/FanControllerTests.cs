using FanControl.Core.Models;
using Xunit;

namespace FanControl.Core.Tests;

public sealed class FanControllerTests
{
    [Fact]
    public void Constructor_ThrowsWhenIdIsNull()
    {
        Assert.Throws<ArgumentException>(() => new FanController(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Constructor_ThrowsWhenIdIsWhitespace(string id)
    {
        Assert.Throws<ArgumentException>(() => new FanController(id));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task UpdateSpeed_ThrowsWhenSpeedIsNotFinite(float speed)
    {
        var controller = new FanController("control-1")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => controller.UpdateSpeed(speed, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateSpeed_DelegatesToHandlerWithSpeedAndCancellation()
    {
        float? receivedSpeed = null;
        CancellationToken receivedToken = default;

        using var cancellationTokenSource = new CancellationTokenSource();
        var controller = new FanController("control-1")
        {
            UpdateSpeedHandler = (speed, cancellationToken) =>
            {
                receivedSpeed = speed;
                receivedToken = cancellationToken;
                return Task.CompletedTask;
            }
        };

        await controller.UpdateSpeed(42.5f, cancellationTokenSource.Token);

        Assert.Equal(42.5f, receivedSpeed);
        Assert.Equal(cancellationTokenSource.Token, receivedToken);
    }

    [Fact]
    public async Task UpdateSpeed_ThrowsByDefaultWhenHandlerNotConfigured()
    {
        var controller = new FanController("control-1");

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.UpdateSpeed(30f, TestContext.Current.CancellationToken));
    }
}
