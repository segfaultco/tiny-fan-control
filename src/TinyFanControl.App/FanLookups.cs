using TinyFanControl.Core.Models;

namespace TinyFanControl.App;

internal static class FanLookups
{
    /// <summary>Gets the fan with <paramref name="fanId"/>, ignoring case, to drive it.</summary>
    /// <exception cref="InvalidOperationException">Thrown when the fan is unknown or nothing can drive it.</exception>
    public static FanDevice GetControllable(this IEnumerable<FanDevice> fans, string fanId)
    {
        var fan = fans.FirstOrDefault(candidate => string.Equals(candidate.Id, fanId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Fan '{fanId}' was not found.");

        return fan.IsControllable ? fan : throw new InvalidOperationException($"Fan '{fanId}' is not controllable.");
    }
}
