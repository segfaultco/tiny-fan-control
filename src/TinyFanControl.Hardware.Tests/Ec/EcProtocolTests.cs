using System.Diagnostics;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Ec;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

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
    public void WriteAndReadBack_WritesTheRegisterAndReturnsWhatTheControllerKept()
    {
        byte? written = null;
        ports.AfterWrite = () =>
        {
            written = ports.Registers[0x2F];
            ports.Registers[0x2F] = 0x05;
        };

        var readBack = controller.WriteAndReadBack(0x2F, 0x07);

        Assert.Equal((byte)0x07, written);
        Assert.Equal(0x05, readBack);
        Assert.Equal([0x2F], ports.AskedFor);
    }

    [Fact]
    public void WriteAndReadBack_WritesAndReadsUnderOneLock()
    {
        Assert.Equal(0x07, controller.WriteAndReadBack(0x2F, 0x07));
        Assert.Equal((1, 1), (busLock.Entries, busLock.Exits));
        Assert.False(busLock.IsHeld);
    }

    [Theory]
    [InlineData(true, 13)]
    [InlineData(false, 12)]
    public void WriteAndReadBack_AsksForTheStatusNoMoreThanItHasTo(bool shared, int accesses)
    {
        ports.AreSharedWithWindows = shared;
        var ec = new EcProtocol(ports, busLock, TimeSpan.FromMilliseconds(5));

        ec.WriteAndReadBack(0x2F, 0x07);

        Assert.Equal(accesses, ports.Accesses);
    }

    [Fact]
    public void WriteAndReadBack_WaitsForAnEventBetweenWriteAndReadBack()
    {
        ports.AfterWrite = () =>
        {
            ports.AfterWrite = null;
            ports.EventPendingForStatusReads = 4;
        };

        Assert.Equal(0x07, controller.WriteAndReadBack(0x2F, 0x07));
        Assert.Equal(0, ports.CommandsDuringAnEvent);
        Assert.Equal((1, 1), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void WriteAndReadBack_TriesAgainWhenTheReadBackAnswerGetsLost()
    {
        ports.AnswersToLose[0x2F] = 1;

        Assert.Equal(0x07, controller.WriteAndReadBack(0x2F, 0x07));
        Assert.Equal([0x2F, 0x2F], ports.AskedFor);
        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void WriteAndReadBack_TriesAgainThenThrowsWhenTheControllerNeverTakesTheByte()
    {
        ports.IsStuck = true;

        Assert.Throws<TimeoutException>(() => controller.WriteAndReadBack(0x2F, 0x80));
        Assert.Equal(0, ports.Registers[0x2F]);
        Assert.Equal((3, 3), (busLock.Entries, busLock.Exits));
        Assert.False(busLock.IsHeld);
    }

    [Fact]
    public void WriteAndReadBack_DoesNotTryAgainWhenTheBusIsHeld()
    {
        busLock.IsHeldElsewhere = true;

        Assert.Throws<TimeoutException>(() => controller.WriteAndReadBack(0x2F, 0x80));
        Assert.Equal((1, 0), (busLock.Entries, busLock.Exits));
        Assert.Equal(0, ports.Accesses);
    }

    [Fact]
    public void WriteAndReadBack_ThrowsAfterDispose()
    {
        controller.Dispose();

        Assert.Throws<ObjectDisposedException>(() => controller.WriteAndReadBack(0x2F, 0x80));
    }

    [Fact]
    public void EveryTransaction_HoldsTheBusLock()
    {
        controller.Read(0x00);
        controller.WriteAndReadBack(0x2F, 0x07);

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
    public void Read_DoesNotTryAgainWhenTheBusIsHeld()
    {
        busLock.IsHeldElsewhere = true;

        Assert.Throws<TimeoutException>(() => controller.Read(0x00));
        Assert.Equal((1, 0), (busLock.Entries, busLock.Exits));
    }

    [Theory]
    [InlineData(true, 30)]
    [InlineData(false, 26)]
    public void TryRead_ReadsFiveTemperaturesUnderOneLock(bool shared, int accesses)
    {
        ports.AreSharedWithWindows = shared;
        var ec = new EcProtocol(ports, busLock, TimeSpan.FromMilliseconds(5));
        byte[] registers = [0x78, 0x79, 0x7A, 0x7B, 0x7C];
        for (var index = 0; index < registers.Length; index++)
            ports.Registers[registers[index]] = (byte)(48 - index);
        var values = new byte?[registers.Length];

        EcRegisters.TryRead(ec, registers, values);

        Assert.Equal([48, 47, 46, 45, 44], values);
        Assert.Equal(accesses, ports.Accesses);
        Assert.Equal((1, 1), (busLock.Entries, busLock.Exits));
    }

    [Theory]
    [InlineData(true, 18)]
    [InlineData(false, 16)]
    public void TryReadWord_ReadsHighLowHighUnderOneLock(bool shared, int accesses)
    {
        ports.AreSharedWithWindows = shared;
        var ec = new EcProtocol(ports, busLock, TimeSpan.FromMilliseconds(5));
        ports.Registers[0x84] = 0x34;
        ports.Registers[0x85] = 0x12;

        Assert.Equal(0x1234, EcRegisters.TryReadWord(ec, 0x84, bigEndian: false));
        Assert.Equal([0x85, 0x84, 0x85], ports.AskedFor);
        Assert.Equal(accesses, ports.Accesses);
        Assert.Equal((1, 1), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void TryReadWord_RestartsAfterAnEvent_EvenWhenOnlyTheLowByteChanged()
    {
        ports.Registers[0x84] = 0x12;
        ports.Registers[0x85] = 0x34;
        ports.AfterRead = () =>
        {
            if (ports.AskedFor.Count == 2)
            {
                ports.Registers[0x85] = 0x56;
                ports.EventPendingForStatusReads = 4;
            }
        };

        Assert.Equal(0x1256, EcRegisters.TryReadWord(controller, 0x84, bigEndian: true));
        Assert.Equal([0x84, 0x85, 0x84, 0x85, 0x84], ports.AskedFor);
        Assert.Equal(0, ports.CommandsDuringAnEvent);
        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void TryReadWord_RestartsFromTheHighByte_WhenTheLowByteGotLost()
    {
        ports.Registers[0x84] = 0x34;
        ports.Registers[0x85] = 0x12;
        ports.AnswersToLose[0x84] = 1;

        Assert.Equal(0x1234, EcRegisters.TryReadWord(controller, 0x84, bigEndian: false));
        Assert.Equal([0x85, 0x84, 0x85, 0x84, 0x85], ports.AskedFor);
        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void TryReadWord_GivesUpAfterThreeInterruptedTransactions()
    {
        ports.AfterRead = () => ports.EventPendingForStatusReads = 3;

        Assert.Null(EcRegisters.TryReadWord(controller, 0x84, bigEndian: false));
        Assert.Equal([0x85, 0x85, 0x85], ports.AskedFor);
        Assert.Equal((3, 3), (busLock.Entries, busLock.Exits));
    }

    /// <param name="answered">After how many reads an event for Windows comes.</param>
    [Theory]
    [InlineData(null, 1, new byte[] { 0x84, 0x85, 0x84, 0x78, 0x79 })]
    [InlineData(2, 3, new byte[] { 0x84, 0x85, 0x84, 0x85, 0x84, 0x78, 0x79 })]
    [InlineData(3, 2, new byte[] { 0x84, 0x85, 0x84, 0x78, 0x79 })]
    [InlineData(4, 2, new byte[] { 0x84, 0x85, 0x84, 0x78, 0x79 })]
    public void TryReadWordAndOthers_ReadsAgainOnlyAWordThatWasCutShort(int? answered, int transactions, byte[] read)
    {
        (ports.Registers[0x84], ports.Registers[0x85]) = (0x12, 0x34);
        (ports.Registers[0x78], ports.Registers[0x79]) = (48, 45);
        ports.AfterRead = () =>
        {
            if (ports.AskedFor.Count == answered)
                ports.EventPendingForStatusReads = 4;
        };
        Span<byte> registers = [0, 0, 0, 0x78, 0x79];
        Span<byte?> values = new byte?[registers.Length];

        Assert.Equal(0x1234, EcRegisters.TryReadWordAndOthers(controller, 0x84, bigEndian: true, registers, values));
        Assert.Equal([48, 45], values[EcRegisters.WordReads..].ToArray());
        Assert.Equal(read, ports.AskedFor);
        Assert.Equal(0, ports.CommandsDuringAnEvent);
        Assert.Equal((transactions, transactions), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void TryRead_CostsNoMoreThanRead_ForOneRegister()
    {
        ports.Registers[0x78] = 48;

        Assert.Equal([48], TryRead(0x78));
        Assert.Equal((6, 1), (ports.Accesses, busLock.Entries));
    }

    [Fact]
    public void TryRead_TouchesNothing_WithoutRegisters()
    {
        Assert.Empty(TryRead());
        Assert.Equal((0, 0), (ports.Accesses, busLock.Entries));
    }

    [Fact]
    public void TryRead_LetsGoOfTheBusAndWaits_WhenAnEventForWindowsComesInBetween()
    {
        ports.Registers[0x78] = 48;
        ports.Registers[0x79] = 45;
        ports.Registers[0x7A] = 40;
        ports.AfterCommand = () =>
        {
            ports.AfterCommand = null;
            ports.EventPendingForStatusReads = 4;
        };

        Assert.Equal([48, 45, 40], TryRead(0x78, 0x79, 0x7A));
        Assert.Equal(0, ports.CommandsDuringAnEvent);
        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void TryRead_LeavesAByteThatArrivesAfterReadData_ToItsOwner()
    {
        ports.Registers[0x78] = 48;
        ports.Registers[0x79] = 45;
        ports.AfterRead = () =>
        {
            ports.AfterRead = null;
            ports.Output = 0x55;
            ports.OutputTakenAfterStatusReads = 3;
        };

        Assert.Equal([48, 45], TryRead(0x78, 0x79));
        Assert.Equal(0, ports.StaleBytesRead);
        Assert.Equal([0x78, 0x79], ports.AskedFor);
        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Theory]
    [InlineData(null)]
    [InlineData((byte)0x55)]
    public void TryRead_WaitsForAnInputByteWrittenAfterReadData_AndItsReply(byte? reply)
    {
        ports.Registers[0x78] = 48;
        ports.Registers[0x79] = 45;
        ports.AfterRead = () =>
        {
            ports.AfterRead = null;
            ports.InputFullForStatusReads = 5;
            ports.ReplyAfterInput = reply;
            ports.OutputTakenAfterStatusReads = 3;
        };

        Assert.Equal([48, 45], TryRead(0x78, 0x79));
        Assert.Equal(0, ports.StaleBytesRead);
        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Fact]
    public void TryRead_AsksAgainOnlyFromTheAnswerThatGotLost()
    {
        ports.Registers[0x78] = 48;
        ports.Registers[0x79] = 45;
        ports.Registers[0x7A] = 40;
        ports.AnswersToLose[0x79] = 1;

        Assert.Equal([48, 45, 40], TryRead(0x78, 0x79, 0x7A));
        Assert.Equal([0x78, 0x79, 0x79, 0x7A], ports.AskedFor);
        Assert.Equal((2, 2), (busLock.Entries, busLock.Exits));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TryRead_MissesOnlyTheRegisterThatNeverAnswers(int silent)
    {
        byte[] registers = [0x78, 0x79, 0x7A];
        byte?[] expected = [48, 45, 40];
        for (var index = 0; index < registers.Length; index++)
            ports.Registers[registers[index]] = expected[index]!.Value;

        ports.AnswersToLose[registers[silent]] = int.MaxValue;
        expected[silent] = null;

        Assert.Equal(expected, TryRead(registers));

        // The usual three times, after the one that cut short the transaction that came to it.
        Assert.Equal(silent == 0 ? 3 : 4, ports.AskedFor.Count(register => register == registers[silent]));
    }

    [Fact]
    public void TryRead_MissesEveryRegister_WhenTheBusIsHeld()
    {
        busLock.IsHeldElsewhere = true;

        Assert.Equal([null, null], TryRead(0x78, 0x79));
        Assert.Equal(0, ports.Accesses);
    }

    [Fact]
    public void Read_IgnoresEventsOnPortsWindowsDoesNotUse()
    {
        ports.AreSharedWithWindows = false;
        ports.EventPendingForStatusReads = int.MaxValue;
        ports.Registers[0x78] = 48;
        var own = new EcProtocol(ports, busLock, TimeSpan.FromMilliseconds(5));

        Assert.Equal(48, own.Read(0x78));
        Assert.Equal(6, ports.Accesses);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_LeavesAWaitingByteToWindowsForLonger_OnlyOnItsPorts(bool shared)
    {
        ports.AreSharedWithWindows = shared;
        ports.Output = 0x55;
        ports.Registers[0x78] = 48;
        var own = new EcProtocol(ports, busLock, TimeSpan.FromMilliseconds(20));

        var start = Stopwatch.GetTimestamp();
        Assert.Equal(48, own.Read(0x78));

        // Ten waits of 20 ms, or one.
        Assert.Equal(shared, Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public void Read_SleepsWhileAnAnswerDoesNotCome()
    {
        ports.IsStuck = true;
        ports.StatusReadTakes = TimeSpan.FromMicroseconds(100);
        var patient = new EcProtocol(ports, busLock, TimeSpan.FromMilliseconds(50));

        Assert.Throws<TimeoutException>(() => patient.Read(0x00));

        // Three attempts of 50 ms: some 10 reads in the first millisecond of each, then one a sleep. Without sleeping, 500.
        Assert.InRange(ports.Accesses, 3, 3 * 75);
    }

    [Fact]
    public void Dispose_ClosesThePortsAndTheLock()
    {
        controller.Dispose();

        Assert.True(ports.IsDisposed);
        Assert.True(busLock.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => controller.Read(0x00));
    }

    private byte?[] TryRead(params byte[] registers)
    {
        var values = new byte?[registers.Length];
        EcRegisters.TryRead(controller, registers, values);
        return values;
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

        public bool AreSharedWithWindows { get; set; } = true;

        /// <summary>Gets how many times a port was read or written.</summary>
        public int Accesses { get; private set; }

        /// <summary>Gets or sets how long the CPU is busy reading the status.</summary>
        public TimeSpan StatusReadTakes { get; set; }

        /// <summary>Gets or sets what happens right after the next command.</summary>
        public Action? AfterCommand { get; set; }

        public Action? AfterRead { get; set; }

        public Action? AfterWrite { get; set; }

        /// <summary>Gets how many more answers each register loses to another reader.</summary>
        public Dictionary<byte, int> AnswersToLose { get; } = [];

        /// <summary>Gets the registers read commands asked for, in order.</summary>
        public List<byte> AskedFor { get; } = [];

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

        public int InputFullForStatusReads { get; set; }

        /// <summary>What the controller gives Windows when it takes the pending input byte.</summary>
        public byte? ReplyAfterInput { get; set; }

        /// <summary>Gets how many commands were written while an event waited for Windows.</summary>
        public int CommandsDuringAnEvent { get; private set; }

        /// <summary>Gets how many bytes were read that no read command of this protocol asked for.</summary>
        public int StaleBytesRead { get; private set; }

        public byte ReadStatus()
        {
            for (var start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start) < StatusReadTakes;)
                Thread.SpinWait(10);

            if (Output is not null && !isOutputAskedFor && OutputTakenAfterStatusReads is > 0 && --OutputTakenAfterStatusReads == 0)
                Output = null;

            if (InputFullForStatusReads > 0 && --InputFullForStatusReads == 0)
                Output = ReplyAfterInput;

            var eventPending = EventPendingForStatusReads > 0 && EventPendingForStatusReads-- > 0;
            var inputFull = IsStuck || InputFullForStatusReads > 0;
            return RequireLock((byte)((inputFull ? 0x02 : 0) | (Output is null ? 0 : 0x01) | (eventPending ? 0x20 : 0)));
        }

        public void WriteCommand(byte command)
        {
            RequireLock(command);
            if (EventPendingForStatusReads > 0)
                CommandsDuringAnEvent++;

            Assert.Null(Output);
            Assert.False(IsStuck || InputFullForStatusReads > 0, "A command was sent while the input buffer was full.");
            state = command switch
            {
                0x80 => State.ReadAddress,
                0x81 => State.WriteAddress,
                _ => throw new InvalidOperationException($"Unexpected command 0x{command:X2}."),
            };
            AfterCommand?.Invoke();
        }

        public void WriteData(byte value)
        {
            RequireLock(value);
            Assert.False(IsStuck, "A byte was written while the controller hadn't taken the one before.");
            switch (state)
            {
                case State.ReadAddress:
                    AskedFor.Add(value);
                    state = State.Idle;
                    if (AnswersToLose.TryGetValue(value, out var lost) && lost > 0)
                    {
                        AnswersToLose[value] = lost - 1;
                        break;
                    }

                    Output = Registers[value];
                    isOutputAskedFor = true;
                    break;

                case State.WriteAddress:
                    address = value;
                    state = State.WriteValue;
                    break;

                case State.WriteValue:
                    Registers[address] = value;
                    state = State.Idle;
                    AfterWrite?.Invoke();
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
            AfterRead?.Invoke();
            return value;
        }

        public void Dispose() => IsDisposed = true;

        private T RequireLock<T>(T value)
        {
            Assert.True(busLock.IsHeld, "The ports were used without the bus lock.");
            Accesses++;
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
