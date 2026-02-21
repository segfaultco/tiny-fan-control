using FanControl.Core.Models;

namespace FanControl.App.Persistence;

public interface IFanControlPersister
{
   Task PersistAsync(IList<FanCurve> fanCurves);
   Task<IReadOnlyCollection<FanCurve>> RehydrateAsync();
}
