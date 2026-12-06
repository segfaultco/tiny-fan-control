using FanControl.Core.Models;

namespace FanControl.App.UseCases;

public sealed class AttachFanControllerUseCase
{
    public Task<AttachFanControllerOutput> ExecuteAsync(
            AttachFanControllerInput input,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (string.IsNullOrWhiteSpace(input.FanId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(input.FanId));
        }

        if (string.IsNullOrWhiteSpace(input.ControllerId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(input.ControllerId));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var fan = input.Fans.FirstOrDefault(candidate => string.Equals(candidate.Id, input.FanId, StringComparison.OrdinalIgnoreCase));
        if (fan is null)
        {
            throw new InvalidOperationException($"Fan '{input.FanId}' was not found.");
        }

        var controller = input.FanControllers.FirstOrDefault(candidate => string.Equals(candidate.Id, input.ControllerId, StringComparison.OrdinalIgnoreCase));
        if (controller is null)
        {
            throw new InvalidOperationException($"Fan controller '{input.ControllerId}' was not found.");
        }

        var replacedController = Attach(fan, controller, input.Fans);
        return Task.FromResult(new AttachFanControllerOutput(fan, replacedController));
    }

    /// <summary>
    /// Makes <paramref name="controller"/> drive <paramref name="fan"/> and no other fan: one that it drove loses it.
    /// </summary>
    /// <returns>The controller <paramref name="fan"/> had before, when it was another one.</returns>
    internal static FanController? Attach(FanDevice fan, FanController controller, IEnumerable<FanDevice> fans)
    {
        foreach (var other in fans)
        {
            if (other != fan && other.FanController == controller)
            {
                other.FanController = null;
            }
        }

        var previousController = fan.FanController;
        fan.FanController = controller;
        return previousController == controller ? null : previousController;
    }
}

public sealed record AttachFanControllerInput(
        string FanId,
        string ControllerId,
        IReadOnlyCollection<FanDevice> Fans,
        IReadOnlyCollection<FanController> FanControllers);

/// <param name="Fan">The fan, now driven by the controller.</param>
/// <param name="ReplacedController">The controller the fan had before, which no fan drives now.</param>
public sealed record AttachFanControllerOutput(
        FanDevice Fan,
        FanController? ReplacedController);
