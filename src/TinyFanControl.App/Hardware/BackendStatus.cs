using TinyFanControl.Core.Hardware;

namespace TinyFanControl.App.Hardware;

/// <summary>A registered backend and how it is doing on this machine.</summary>
/// <param name="Id">The backend's id, e.g. <c>lhm</c>.</param>
/// <param name="Probe">Whether the machine has the backend's hardware, and why, or how the backend failed. A supported backend is open.</param>
public sealed record BackendStatus(string Id, BackendProbe Probe);
