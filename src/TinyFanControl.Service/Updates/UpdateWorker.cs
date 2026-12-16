using TinyFanControl.Ipc;
using TinyFanControl.Update;

namespace TinyFanControl.Service.Updates;

/// <summary>Runs the update engine, for as long as the service runs, and is all that the rest of the service knows of it.</summary>
public sealed class UpdateWorker(UpdateEngine engine) : BackgroundService
{
    private UpdateEngine Engine { get; } = engine ?? throw new ArgumentNullException(nameof(engine));

    private CachedStatus? _cachedStatus;

    private sealed class CachedStatus(UpdateStatus source, UpdateStatusDto dto)
    {
        public UpdateStatus Source { get; } = source;
        public UpdateStatusDto Dto { get; } = dto;
    }

    /// <summary>What clients are told.</summary>
    public UpdateStatusDto Status
    {
        get
        {
            var status = Engine.Status;
            var cached = Volatile.Read(ref _cachedStatus);
            if (cached is not null && ReferenceEquals(cached.Source, status))
            {
                return cached.Dto;
            }

            var dto = new UpdateStatusDto(
                (UpdatePhaseDto)status.Phase,
                status.Current.ToString(),
                status.Available?.ToString(),
                status.Percent,
                status.AutomaticChecks,
                status.LastChecked,
                status.CheckError,
                status.InstallError,
                status.JustUpdated);
            Volatile.Write(ref _cachedStatus, new CachedStatus(status, dto));
            return dto;
        }
    }

    /// <summary>Does what a client asks, or rather starts to: the status tells how it goes.</summary>
    public void Handle(IMessage request)
    {
        switch (request)
        {
            case CheckForUpdatesMessage:
                Engine.RequestCheck();
                break;
            case InstallUpdateMessage:
                Engine.RequestInstall();
                break;
            case SetUpdateChecksMessage set:
                Engine.SetAutomaticChecks(set.Automatic);
                break;
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Engine.RunAsync(stoppingToken);
}
