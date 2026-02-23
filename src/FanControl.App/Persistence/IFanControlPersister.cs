namespace FanControl.App.Persistence;

public interface IFanControlPersister
{
    Task PersistAsync(FanControlAppSnapshot snapshot);
    Task<FanControlAppSnapshot> RehydrateAsync();
}
