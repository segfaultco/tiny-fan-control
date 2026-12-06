using FanControl.Core.Hardware;

namespace FanControl.App.Hardware;

/// <summary>A registered backend and what its probe found on this machine.</summary>
/// <param name="Id">The backend's id, e.g. <c>lhm</c>.</param>
/// <param name="Probe">Whether the machine has the backend's hardware, and why; a supported backend is open.</param>
public sealed record BackendStatus(string Id, BackendProbe Probe);
