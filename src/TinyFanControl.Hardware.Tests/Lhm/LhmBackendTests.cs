using Microsoft.Extensions.Logging;
using TinyFanControl.Hardware.Lhm;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

public sealed class LhmBackendTests
{
    [Fact]
    public void OpenGroups_OpensTheGroupsAfterOneThatFails()
    {
        var log = new LogRecorder();
        List<string> opened = [];

        LhmBackend.OpenGroups(
        [
            ("motherboard", true, () => throw new InvalidOperationException("No Super I/O chip answered.")),
            ("CPU", true, () => opened.Add("CPU")),
            ("GPU", false, () => opened.Add("GPU")),
            ("fan controller", true, () => opened.Add("fan controller")),
        ], log);

        Assert.Equal(["CPU", "fan controller"], opened);
        Assert.Equal([LogLevel.Warning], log.Levels);
    }
}
