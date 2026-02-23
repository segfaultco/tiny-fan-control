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

        var reboundFans = input.Fans
                .Select(existingFan =>
                {
                    if (string.Equals(existingFan.Id, fan.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        return existingFan with { FanController = controller };
                    }

                    if (string.Equals(existingFan.FanController?.Id, controller.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        return existingFan with { FanController = null };
                    }

                    return existingFan;
                })
                .ToArray();

        return Task.FromResult(new AttachFanControllerOutput(reboundFans));
    }
}

public sealed record AttachFanControllerInput(
        string FanId,
        string ControllerId,
        IReadOnlyCollection<FanDevice> Fans,
        IReadOnlyCollection<FanController> FanControllers);

public sealed record AttachFanControllerOutput(
        IReadOnlyCollection<FanDevice> Fans);
