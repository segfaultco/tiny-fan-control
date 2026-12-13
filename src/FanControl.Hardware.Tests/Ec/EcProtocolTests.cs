using FanControl.Hardware.Ec.Transport;
using FanControl.Hardware.Ec;
using Xunit;

namespace FanControl.Hardware.Tests.Ec;

public sealed class EcProtocolTests
{
    private readonly FakeBusLock busLock = new();
    private readonly FakePorts ports;
    private readonly EcProtocol controller;

    public EcProtocolTests()
    {
        ports = new FakePorts(busLock);
        controller = new EcProtocol(ports, busLock, TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public void Read_GetsTheRegister()
    {
        ports.Registers[0x84] = 0x2A;

        Assert.Equal(0x2A, controller.Read(0x84));
    }

    [Fact]
    public void Write_SetsTheRegister()
    {
        controller.Write(0x2F, 0x80);

        Assert.Equal(0x80, ports.Registers[0x2F]);
    }

    [Fact]
    public void EveryTransaction_HoldsTheBusLock()
    {
        controller.Read(0x00);
        controller.Write(0x2F, 0x07);

        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void Read_DrainsAByteNobodyTook()
    {
        ports.Registers[0x78] = 48;
        ports.Output = 0x55;

        Assert.Equal(48, controller.Read(0x78));
    }

    [Fact]
    public void Read_LeavesAWaitingByteToTheOwnerWhoTakesIt()
    {
        ports.Registers[0x78] = 48;
        ports.Output = 0x55;
        ports.OutputTakenAfterStatusReads = 3;

        Assert.Equal(48, controller.Read(0x78));
        Assert.Equal(0, ports.StaleBytesRead);
    }

    [Fact]
    public void Read_WaitsWhileTheControllerHasAnEventForWindows()
    {
        ports.Registers[0x78] = 48;
        ports.EventPendingForStatusReads = 3;

        Assert.Equal(48, controller.Read(0x78));
        Assert.Equal(0, ports.CommandsDuringAnEvent);
    }

    [Fact]
    public void Read_GoesOnWhenAnEventIsNeverCollected()
    {
        ports.Registers[0x78] = 48;
        ports.EventPendingForStatusReads = int.MaxValue;

        Assert.Equal(48, controller.Read(0x78));
    }

    [Fact]
    public void Read_TriesAgainThenThrowsWhenTheControllerNeverAnswers()
    {
        ports.IsStuck = true;

        Assert.Throws<TimeoutException>(() => controller.Read(0x00));
        Assert.Equal((3, 3), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void Write_ThrowsWhenTheControllerNeverTakesTheByte()
    {
        ports.IsStuck = true;

        Assert.Throws<TimeoutException>(() => controller.Write(0x2F, 0x80));
        Assert.Equal(0, ports.Registers[0x2F]);
    }

    [Fact]
    public void Read_DoesNotTryAgainWhenTheBusIsHeld()
    {
        busLock.IsHeldElsewhere = true;

        Assert.Throws<TimeoutException>(() => controller.Read(0x00));
        Assert.Equal((1, 0), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void Dispose_ClosesThePortsAndTheLock()
    {
        controller.Dispose();

        Assert.True(ports.IsDisposed);
        Assert.True(busLock.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => controller.Read(0x00));
    }

    /// <summary>
    /// A controller that takes each byte at once, as the ACPI specification lays its protocol out. Fails a test that touches
    /// it without the bus lock.
    /// </summary>
    private sealed class FakePorts(FakeBusLock busLock) : IEcPorts
    {
        private State state;
        private byte address;

        /// <summary>True while the waiting byte is the answer to this protocol's own read command.</summary>
        private bool isOutputAskedFor;

        private enum State
        {
            Idle,
            ReadAddress,
            WriteAddress,
            WriteValue,
        }

        public byte[] Registers { get; } = new byte[256];

        /// <summary>Gets or sets the byte waiting in the output buffer.</summary>
        public byte? Output { get; set; }

        /// <summary>Gets or sets whether the controller never takes a byte.</summary>
        public bool IsStuck { get; set; }

        public bool IsDisposed { get; private set; }

        /// <summary>
        /// Gets or sets after how many status reads someone else, such as Windows' own driver, takes the waiting byte.
        /// </summary>
        public int? OutputTakenAfterStatusReads { get; set; }

        /// <summary>Gets or sets for how many more status reads the controller has an event for Windows to collect.</summary>
        public int EventPendingForStatusReads { get; set; }

        /// <summary>Gets how many commands were written while an event waited for Windows.</summary>
        public int CommandsDuringAnEvent { get; private set; }

        /// <summary>Gets how many bytes were read that no read command of this protocol asked for.</summary>
        public int StaleBytesRead { get; private set; }

        public byte ReadStatus()
        {
            if (Output is not null && !isOutputAskedFor && OutputTakenAfterStatusReads is > 0 && --OutputTakenAfterStatusReads == 0)
                Output = null;

            var eventPending = EventPendingForStatusReads > 0 && EventPendingForStatusReads-- > 0;
            return RequireLock((byte)((IsStuck ? 0x02 : 0) | (Output is null ? 0 : 0x01) | (eventPending ? 0x20 : 0)));
        }

        public void WriteCommand(byte command)
        {
            RequireLock(command);
            if (EventPendingForStatusReads > 0)
                CommandsDuringAnEvent++;

            Assert.False(IsStuck, "A byte was written while the controller hadn't taken the one before.");
            state = command switch
            {
                0x80 => State.ReadAddress,
                0x81 => State.WriteAddress,
                _ => throw new InvalidOperationException($"Unexpected command 0x{command:X2}."),
            };
        }

        public void WriteData(byte value)
        {
            RequireLock(value);
            Assert.False(IsStuck, "A byte was written while the controller hadn't taken the one before.");
            switch (state)
            {
                case State.ReadAddress:
                    Output = Registers[value];
                    isOutputAskedFor = true;
                    state = State.Idle;
                    break;

                case State.WriteAddress:
                    address = value;
                    state = State.WriteValue;
                    break;

                case State.WriteValue:
                    Registers[address] = value;
                    state = State.Idle;
                    break;

                default:
                    throw new InvalidOperationException("A data byte came without a command.");
            }
        }

        public byte ReadData()
        {
            var value = RequireLock(Output ?? (byte)0);
            if (!isOutputAskedFor)
                StaleBytesRead++;

            Output = null;
            isOutputAskedFor = false;
            return value;
        }

        public void Dispose() => IsDisposed = true;

        private T RequireLock<T>(T value)
        {
            Assert.True(busLock.IsHeld, "The ports were used without the bus lock.");
            return value;
        }
    }

    private sealed class FakeBusLock : IEcBusLock
    {
        public bool IsHeld { get; private set; }

        public bool IsHeldElsewhere { get; set; }

        public int Entries { get; private set; }

        public int Exits { get; private set; }

        public bool IsDisposed { get; private set; }

        public void Enter()
        {
            Entries++;
            if (IsHeldElsewhere)
                throw new TimeoutException("Held elsewhere.");

            Assert.False(IsHeld, "The lock was taken twice.");
            IsHeld = true;
        }

        public void Exit()
        {
            Assert.True(IsHeld, "The lock was let go without being taken.");
            IsHeld = false;
            Exits++;
        }

        public void Dispose() => IsDisposed = true;
    }
}
