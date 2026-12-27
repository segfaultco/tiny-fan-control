using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App;

/// <summary>
/// Checking the fan headers: which of the fans that read 0 RPM are fans that stopped, and which are headers nothing
/// reports a speed on. A board reports every header its chip has, plugged in or not, and both read 0 RPM until driven.
/// </summary>
/// <remarks>
/// <para>
/// Each such fan in turn runs at full speed as an identification: out of its curve, and handed back at the end. Its speed
/// is read every <see cref="HeaderCheckReadInterval"/>, for up to <see cref="HeaderCheckReads"/> reads, and it stops at
/// the first speed. A client that identifies a fan goes first: the check ends there, and the client may start it again.
/// </para>
/// <para>
/// It runs in the background slot that a search or a test of fan controls uses: one of them at a time, and each is
/// cancelled and waited for before the machine sleeps or the service stops. Nothing is saved: a fan plugged in later
/// turns, and the clients see that it does.
/// </para>
/// </remarks>
public sealed partial class TinyFanControlApp
{
    /// <summary>How long between two reads of the header being checked.</summary>
    internal static readonly TimeSpan HeaderCheckReadInterval = TimeSpan.FromSeconds(1);

    /// <summary>How many reads a header gets: a stopped fan spins up in 1 to 3 seconds, and a chip counts pulses for one more.</summary>
    internal const int HeaderCheckReads = 6;

    /// <summary>Replaced, never changed: clients read it outside the gate.</summary>
    private volatile HeaderCheckStatus headerCheckStatus = HeaderCheckStatus.Initial;

    public HeaderCheckStatus HeaderCheck => headerCheckStatus;

    public async Task StartHeaderCheckAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("checking the fan headers", cancellationToken).ConfigureAwait(false);

        RequireDiscoveryIdle();

        // Read now rather than trust the last refresh: no client may have watched since.
        await Hardware.UpdateAsync(ReadScope.All, cancellationToken).ConfigureAwait(false);
        foreach (var fan in Hardware.Fans)
        {
            await fan.Refresh(cancellationToken).ConfigureAwait(false);
        }

        // A fan without a reading has nothing to check, and one that turns has shown it is there.
        var fans = Fans.Where(fan => fan.IsControllable && fan.CurrentSpeed is < 1f).ToArray();
        if (fans.Length == 0)
        {
            headerCheckStatus = new HeaderCheckStatus(HeaderCheckState.Done, []);
            return;
        }

        headerCheckStatus = new HeaderCheckStatus(
            HeaderCheckState.Checking,
            [.. fans.Select(fan => new HeaderCheckResult(fan.Id, HeaderCheckOutcome.Waiting))]);
        WakeRequested?.Invoke();
        StartBackground(token => CheckHeadersAsync(fans, token), publish: done =>
        {
            headerCheckStatus = done;
            WakeRequested?.Invoke();
        });
    }

    public Task CancelHeaderCheckAsync(CancellationToken cancellationToken = default) =>
        CancelRunAsync(headerCheck: true, cancellationToken);

    /// <summary>Checks each of <paramref name="fans"/> in turn. Never throws: how it went is in what it returns.</summary>
    private async Task<HeaderCheckStatus> CheckHeadersAsync(FanDevice[] fans, CancellationToken cancellationToken)
    {
        var results = headerCheckStatus.Fans.ToArray();
        for (var i = 0; i < fans.Length; i++)
        {
            results[i] = results[i] with { Outcome = HeaderCheckOutcome.Checking };
            headerCheckStatus = headerCheckStatus with { Fans = [.. results] };
            var outcome = HeaderCheckOutcome.NotChecked;
            try
            {
                outcome = await CheckHeaderAsync(fans[i], cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Logger.LogWarning(exception, "Checking the header of fan {FanId} failed.", fans[i].Id);
                results[i] = results[i] with { Outcome = HeaderCheckOutcome.NotChecked };
                continue; // the other headers may well work
            }

            results[i] = results[i] with { Outcome = outcome };
            headerCheckStatus = headerCheckStatus with { Fans = [.. results] };
            if (outcome is HeaderCheckOutcome.NotChecked)
                break;
        }

        for (var i = 0; i < results.Length; i++)
        {
            if (results[i].Outcome is HeaderCheckOutcome.Waiting)
                results[i] = results[i] with { Outcome = HeaderCheckOutcome.NotChecked };
        }

        return new HeaderCheckStatus(HeaderCheckState.Done, results);
    }

    /// <summary>
    /// Runs <paramref name="fan"/> at full speed until it reports a speed, or its reads run out, then hands it back.
    /// <see cref="HeaderCheckOutcome.NotChecked"/> when a client identifies a fan, before or during its turn.
    /// </summary>
    private async Task<HeaderCheckOutcome> CheckHeaderAsync(FanDevice fan, CancellationToken cancellationToken)
    {
        var controller = fan.FanController ?? throw new InvalidOperationException($"Fan '{fan.Id}' is not controllable.");
        Identification running;
        using (await TakeTurnAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!MayDrive)
                throw new InvalidOperationException("The fans are with their firmware: the machine is going to sleep, or a fan control is being tested.");
            if (identification is not null)
                return HeaderCheckOutcome.NotChecked;

            running = new Identification(fan.Id, controller, Time.GetTimestamp(), ByCheck: true);
            await RunAtFullSpeedAsync(running, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var scope = ReadScope.Only(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fan.Id, controller.Id });
            for (var read = 0; read < HeaderCheckReads; read++)
            {
                await Task.Delay(HeaderCheckReadInterval, Time, cancellationToken).ConfigureAwait(false);

                using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);
                if (!ReferenceEquals(identification, running))
                    return HeaderCheckOutcome.NotChecked;

                await Hardware.UpdateAsync(scope, cancellationToken).ConfigureAwait(false);
                await fan.Refresh(cancellationToken).ConfigureAwait(false);
                if (fan.CurrentSpeed is >= 1f)
                    return HeaderCheckOutcome.Spins;
            }

            return HeaderCheckOutcome.NoSpeedSignal;
        }
        finally
        {
            using var turn = await TakeTurnAsync(CancellationToken.None).ConfigureAwait(false);
            if (ReferenceEquals(identification, running))
                await EndIdentificationAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
