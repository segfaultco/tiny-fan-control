using TinyFanControl.Storage;
using TinyFanControl.Update;

namespace TinyFanControl.Persistence;

public sealed class UpdateStateStore(string path) : IUpdateStateStore
{
    public UpdateState Rehydrate() =>
        StoreFile.TryRead(path, PersistenceContext.Default.UpdateState, out var state) && state is not null
            ? state
            : new UpdateState();

    public void Persist(UpdateState state) =>
        StoreFile.Write(path, state, PersistenceContext.Default.UpdateState);
}
