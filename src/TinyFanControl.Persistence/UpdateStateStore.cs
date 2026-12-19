using TinyFanControl.Storage;
using TinyFanControl.Update;

namespace TinyFanControl.Persistence;

public sealed class UpdateStateStore(string path) : IUpdateStateStore
{
    public UpdateState Rehydrate()
    {
        try
        {
            return StoreFile.TryRead(path, PersistenceContext.Default.UpdateState, out var state) && state is not null
                ? state
                : new UpdateState();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The updater's file is no reason for the service not to start, and the fans not to be driven.
            return new UpdateState();
        }
    }

    public void Persist(UpdateState state) =>
        StoreFile.Write(path, state, PersistenceContext.Default.UpdateState);
}
