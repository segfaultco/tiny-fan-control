using FanControl.Core.Models;

namespace FanControl.App.UseCases;

public static class AttachFanControllerUseCase
{
    public static void Execute(AttachFanControllerInput input)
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

        Attach(fan, controller, input.Fans);
    }

    /// <summary>
    /// Makes <paramref name="controller"/> drive <paramref name="fan"/> and no other fan: one that it drove loses it.
    /// </summary>
    internal static void Attach(FanDevice fan, FanController controller, IEnumerable<FanDevice> fans)
    {
        foreach (var other in fans)
        {
            if (other != fan && other.FanController == controller)
            {
                other.FanController = null;
            }
        }

        fan.FanController = controller;
    }
}

public sealed record AttachFanControllerInput(
        string FanId,
        string ControllerId,
        IReadOnlyCollection<FanDevice> Fans,
        IReadOnlyCollection<FanController> FanControllers);
