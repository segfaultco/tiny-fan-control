using LibreHardwareMonitor.Hardware;
using TinyFanControl.Hardware.Lhm.Direct;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

public sealed class CpuTemperaturesTests
{
    private static readonly GroupAffinity[] Cores = [GroupAffinity.Single(0, 0), GroupAffinity.Single(0, 2)];

    private readonly FakeMsrs msrs = new();
    private readonly FakeSmn smn = new();

    [Fact]
    public void Intel_ReadsOnlyThePackageRegisterForThePackage()
    {
        using var reader = CreateIntel();
        msrs.Package = Status(below: 38);

        ReadOnly(reader, "CPU Package");

        Assert.Equal(62f, ValueOf(reader, "CPU Package"));
        Assert.Equal([(IntelCpuTemperatures.PackageThermalStatus, null)], msrs.Reads);
    }

    [Fact]
    public void Intel_ReadsACoresRegisterOnThatCore()
    {
        using var reader = CreateIntel();
        msrs.Cores[Cores[1].Mask] = Status(below: 45);

        ReadOnly(reader, "CPU Core #2");

        Assert.Equal(55f, ValueOf(reader, "CPU Core #2"));
        Assert.Equal([(IntelCpuTemperatures.CoreThermalStatus, Cores[1].Mask)], msrs.Reads);
    }

    [Fact]
    public void Intel_TakesTheHighestAndTheMeanOfTheCores()
    {
        using var reader = CreateIntel();
        msrs.Cores[Cores[0].Mask] = Status(below: 40);
        msrs.Cores[Cores[1].Mask] = Status(below: 50);

        ReadOnly(reader, "Core Max", "Core Average");

        Assert.Equal(60f, ValueOf(reader, "Core Max"));
        Assert.Equal(55f, ValueOf(reader, "Core Average"));
        Assert.Equal(2, msrs.Reads.Count);
    }

    [Fact]
    public void Intel_GivesNothingForARegisterThatIsNotValidOrNotRead()
    {
        using var reader = CreateIntel();
        msrs.Package = 38 << 16; // the bit that says the reading is valid is missing

        ReadOnly(reader, "CPU Package", "Core Max");

        Assert.Null(ValueOf(reader, "CPU Package"));
        Assert.Null(ValueOf(reader, "Core Max"));
    }

    [Fact]
    public void Intel_IsLeftAloneWhenItsCoresAreNotTheOnesExpected() =>
        Assert.Null(IntelCpuTemperatures.TryCreate(IntelCpu().Sensors, [Cores[0]], msrs));

    /// <summary>The top 11 bits are eighths of a degree; bit 19 moves the range to start at -49 °C.</summary>
    [Theory]
    [InlineData(0x4C800000u, 76.5f)]
    [InlineData(0x4C880000u, 27.5f)]
    public void Amd_DecodesTheControlTemperature(uint value, float expected) =>
        Assert.Equal(expected, AmdCpuTemperatures.DecodeControl(value));

    [Theory]
    [InlineData(0x0B40u, 55f)] // 2880 / 8 - 305
    [InlineData(0xFFFFFB40u, 55f)] // only the low 12 bits count
    [InlineData(0x0000u, null)]
    [InlineData(0x0FFFu, null)] // 207 °C: no CCD there
    public void Amd_DecodesACcdsTemperature(uint value, float? expected) =>
        Assert.Equal(expected, AmdCpuTemperatures.DecodeCcd(value));

    [Fact]
    public void Amd_ReadsOneRegisterForTheControlTemperature()
    {
        using var reader = CreateAmd(model: 0x21);
        smn.Registers[AmdCpuTemperatures.ControlTemperature] = 0x4C800000;

        ReadOnly(reader, "Core (Tctl/Tdie)");

        Assert.Equal(76.5f, ValueOf(reader, "Core (Tctl/Tdie)"));
        Assert.Equal([AmdCpuTemperatures.ControlTemperature], smn.Reads);
        Assert.False(smn.IsHeld);
    }

    [Theory]
    [InlineData(0x21u, AmdCpuTemperatures.FirstCcdTemperature)]
    [InlineData(0x61u, AmdCpuTemperatures.FirstCcdTemperatureZen4)]
    public void Amd_FindsTheCcdsOfTheModel(uint model, uint firstAddress)
    {
        using var reader = CreateAmd(model);
        smn.Registers[firstAddress] = 0x0B40; // 55 °C
        smn.Registers[firstAddress + 4] = 0x0B90; // 65 °C

        ReadOnly(reader, "CCDs Max (Tdie)", "CCDs Average (Tdie)");

        Assert.Equal(65f, ValueOf(reader, "CCDs Max (Tdie)"));
        Assert.Equal(60f, ValueOf(reader, "CCDs Average (Tdie)"));
        Assert.Equal([firstAddress, firstAddress + 4], smn.Reads);
    }

    /// <summary>Early Ryzens report a control temperature above the real one.</summary>
    [Fact]
    public void Amd_KeepsTheOffsetBetweenTheControlAndTheRealTemperature()
    {
        var cpu = new FakeHardware(HardwareType.Cpu, "AMD Ryzen 7 2700X", "amdcpu", "0");
        cpu.AddSensor(SensorType.Temperature, "temperature", 0, 60f, "Core (Tctl)");
        cpu.AddSensor(SensorType.Temperature, "temperature", 1, 50f, "Core (Tdie)");
        using var reader = AmdCpuTemperatures.TryCreate(cpu.Sensors, 0x08, smn)!;
        smn.Registers[AmdCpuTemperatures.ControlTemperature] = 0x4C800000;

        ReadOnly(reader, "Core (Tctl)", "Core (Tdie)");

        Assert.Equal(76.5f, ValueOf(reader, "Core (Tctl)"));
        Assert.Equal(66.5f, ValueOf(reader, "Core (Tdie)"));
        Assert.Single(smn.Reads);
    }

    [Fact]
    public void Amd_GivesNothingWhileAnotherProgramHoldsThePort()
    {
        using var reader = CreateAmd(model: 0x21);
        smn.Registers[AmdCpuTemperatures.ControlTemperature] = 0x4C800000;
        ReadOnly(reader, "Core (Tctl/Tdie)");
        smn.Reads.Clear();
        smn.IsBusy = true;

        ReadOnly(reader, "Core (Tctl/Tdie)", "CCDs Max (Tdie)");

        Assert.Null(ValueOf(reader, "Core (Tctl/Tdie)"));
        Assert.Null(ValueOf(reader, "CCDs Max (Tdie)"));
        Assert.Empty(smn.Reads);
    }

    [Fact]
    public void Amd_IsLeftAloneWithoutAControlTemperature() =>
        Assert.Null(AmdCpuTemperatures.TryCreate(IntelCpu().Sensors, 0x21, smn));

    private IntelCpuTemperatures CreateIntel() => IntelCpuTemperatures.TryCreate(IntelCpu().Sensors, Cores, msrs)!;

    private AmdCpuTemperatures CreateAmd(uint model)
    {
        var cpu = new FakeHardware(HardwareType.Cpu, "AMD Ryzen 9 5900X", "amdcpu", "0");
        cpu.AddSensor(SensorType.Temperature, "temperature", 2, 50f, "Core (Tctl/Tdie)");
        cpu.AddSensor(SensorType.Temperature, "temperature", 3, 50f, "CCD1 (Tdie)");
        cpu.AddSensor(SensorType.Temperature, "temperature", 4, 50f, "CCD2 (Tdie)");
        cpu.AddSensor(SensorType.Temperature, "temperature", 5, 50f, "CCDs Max (Tdie)");
        cpu.AddSensor(SensorType.Temperature, "temperature", 6, 50f, "CCDs Average (Tdie)");
        return AmdCpuTemperatures.TryCreate(cpu.Sensors, model, smn)!;
    }

    /// <summary>The sensors LibreHardwareMonitor gives an Intel CPU with two cores.</summary>
    private static FakeHardware IntelCpu()
    {
        var cpu = new FakeHardware(HardwareType.Cpu, "Intel Core i7", "intelcpu", "0");
        cpu.AddSensor(SensorType.Load, "load", 0, 10f, "CPU Core #1");
        cpu.AddSensor(SensorType.Temperature, "temperature", 0, 50f, "CPU Core #1", tjMax: 100f);
        cpu.AddSensor(SensorType.Temperature, "temperature", 1, 50f, "CPU Core #2", tjMax: 100f);
        cpu.AddSensor(SensorType.Temperature, "temperature", 2, 50f, "CPU Package", tjMax: 100f);
        cpu.AddSensor(SensorType.Temperature, "temperature", 3, 50f, "CPU Core #1 Distance to TjMax");
        cpu.AddSensor(SensorType.Temperature, "temperature", 4, 50f, "CPU Core #2 Distance to TjMax");
        cpu.AddSensor(SensorType.Temperature, "temperature", 5, 50f, "Core Max");
        cpu.AddSensor(SensorType.Temperature, "temperature", 6, 50f, "Core Average");
        return cpu;
    }

    private static ulong Status(uint below) => (1UL << 31) | (below << 16);

    private static void ReadOnly(IDirectReader reader, params string[] names)
    {
        foreach (var reading in reader.Readings)
            reading.IsDue = names.Contains(reading.Sensor.Name);

        reader.Read();
    }

    private static float? ValueOf(IDirectReader reader, string name) => reader.Readings.Single(reading => reading.Sensor.Name == name).Value;

    private sealed class FakeMsrs : IMsrReader
    {
        public Dictionary<ulong, ulong> Cores { get; } = [];

        public ulong? Package { get; set; }

        public List<(uint Register, ulong? Core)> Reads { get; } = [];

        public ulong? Read(uint register, GroupAffinity? core)
        {
            Reads.Add((register, core?.Mask));
            return core is { } affinity ? Cores.TryGetValue(affinity.Mask, out var value) ? value : null : Package;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeSmn : ISmnReader
    {
        public Dictionary<uint, uint> Registers { get; } = [];

        public List<uint> Reads { get; } = [];

        public bool IsBusy { get; set; }

        public bool IsHeld { get; private set; }

        public bool TryEnter() => IsHeld = !IsBusy;

        public void Exit() => IsHeld = false;

        public uint? Read(uint address)
        {
            Assert.True(IsHeld);
            Reads.Add(address);
            return Registers.TryGetValue(address, out var value) ? value : null;
        }

        public void Dispose()
        {
        }
    }
}
