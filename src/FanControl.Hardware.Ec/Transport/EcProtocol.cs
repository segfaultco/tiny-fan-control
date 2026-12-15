using System.Diagnostics;

namespace FanControl.Hardware.Ec.Transport;

/// <summary>The embedded controller's two I/O ports: one for its status and commands, one for data.</summary>
internal interface IEcPorts : IDisposable
{
    /// <summary>Gets whether Windows' own driver uses these ports too, and collects the controller's events there.</summary>
    bool AreSharedWithWindows { get; }

    byte ReadStatus();

    void WriteCommand(byte command);

    byte ReadData();

    void WriteData(byte value);
}

/// <summary>What keeps two programs from talking to the embedded controller at once.</summary>
internal interface IEcBusLock : IDisposable
{
    /// <exception cref="TimeoutException">Thrown when another program held it too long.</exception>
    void Enter();

    void Exit();
}

/// <summary>
/// Reads and writes the embedded controller's registers through its ports, by the protocol of the ACPI specification
/// (section 12.3): a command, then the register, then the value, each once the controller has taken the byte before.
/// </summary>
/// <remarks>
/// <para>
/// Every port access is a call into a driver, which takes longer than the controller does to answer, so a read asks for the
/// status as few times as the protocol allows.
/// </para>
/// <para>
/// Windows' own driver talks to the standard ports and doesn't take <see cref="IEcBusLock"/>, so a transaction can meet one
/// of its own. Transactions are kept short, and one that doesn't complete is tried again from the register it had reached.
/// Two things keep out of its way: while the controller has an event for Windows to collect (<c>SCI_EVT</c>), no
/// register is asked for and a transaction under way ends; and a byte waiting in the output buffer is read away at once
/// only when this protocol asked for it. Anyone else's is left to its owner for much longer than any reader waits.
/// </para>
/// </remarks>
internal sealed class EcProtocol : IEmbeddedController
{
    private const byte OutputBufferFull = 0x01;
    private const byte InputBufferFull = 0x02;
    private const byte EventPending = 0x20;

    private const byte ReadCommand = 0x80;
    private const byte WriteCommand = 0x81;

    private const int Attempts = 3;

    /// <summary>A byte the controller gave nobody, from a transaction that was cut short. Read away before starting.</summary>
    private const int StaleBytesToDrain = 4;

    /// <summary>How many of the usual waits a byte is left to Windows' own driver, which may have asked for it.</summary>
    private const int WindowsByteWaits = 10;

    /// <summary>How long to keep asking before sleeping in between: an answer lost to another reader never comes.</summary>
    private static readonly long BusyWaitTicks = Stopwatch.Frequency / 1000;

    private readonly IEcPorts ports;
    private readonly IEcBusLock busLock;
    private readonly long waitTicks;

    /// <summary>The event bit, where an event is Windows' to collect; elsewhere nothing, as nobody would clear it.</summary>
    private readonly byte windowsEvent;

    /// <summary>How many of the usual waits a byte this protocol didn't ask for is left to its owner.</summary>
    private readonly int foreignByteWaits;

    private bool disposed;

    /// <summary>Whether a read of this protocol's was cut short before its byte came, so a waiting byte may be its own.</summary>
    private bool owesByte;

    /// <summary>What the controller's status last read.</summary>
    private byte status;

    /// <param name="ports">The controller's ports.</param>
    /// <param name="busLock">Taken for each transaction.</param>
    /// <param name="wait">How long the controller may take to take or give a byte.</param>
    public EcProtocol(IEcPorts ports, IEcBusLock busLock, TimeSpan wait)
    {
        this.ports = ports;
        this.busLock = busLock;
        waitTicks = (long)(wait.TotalSeconds * Stopwatch.Frequency);
        (windowsEvent, foreignByteWaits) = ports.AreSharedWithWindows ? (EventPending, WindowsByteWaits) : ((byte)0, 1);
    }

    public byte Read(byte register)
    {
        byte? value = null;
        Run([register], new Span<byte?>(ref value), written: null);
        return value!.Value;
    }

    public void TryRead(ReadOnlySpan<byte> registers, Span<byte?> values)
    {
        for (var done = 0; done < registers.Length;)
        {
            try
            {
                done += Run(registers[done..], values[done..], written: null);
            }
            catch (TimeoutException)
            {
                values[done++] = null;
            }
        }
    }

    public void Write(byte register, byte value) => Run([register], [], value);

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        ports.Dispose();
        busLock.Dispose();
    }

    /// <summary>
    /// Writes <paramref name="written"/> to the first register, or reads as many of the registers as one transaction can,
    /// and at least the first.
    /// </summary>
    /// <remarks>
    /// The transaction ends early, and lets go of the bus, when an answer doesn't come or Windows has an event to collect:
    /// what was read by then counts, and only the rest is left to read.
    /// </remarks>
    /// <returns>How many registers it read or wrote.</returns>
    /// <exception cref="TimeoutException">Thrown when the first register didn't answer, or another program held the bus.</exception>
    private int Run(ReadOnlySpan<byte> registers, Span<byte?> values, byte? written)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        for (var attempt = 1; ; attempt++)
        {
            var done = 0;
            busLock.Enter();
            try
            {
                WaitUntilIdle();
                if (written is { } value)
                {
                    Send(WriteCommand, registers[0], value);
                    return 1;
                }

                // Taking an answer leaves both buffers empty, so only an event that came meanwhile has to be waited for.
                do
                {
                    values[done] = Receive(registers[done]);
                    done++;
                }
                while (done < registers.Length && (status & (InputBufferFull | windowsEvent)) == 0);

                return done;
            }
            catch (TimeoutException) when (done > 0)
            {
                return done;
            }
            catch (TimeoutException) when (attempt < Attempts)
            {
            }
            finally
            {
                busLock.Exit();
            }
        }
    }

    /// <summary>Waits until the controller can take a command. It usually can, which one look at its status tells.</summary>
    private void WaitUntilIdle()
    {
        if ((ReadStatus() & (OutputBufferFull | InputBufferFull | windowsEvent)) == 0)
            return;

        Drain();

        // Windows collects an event with a transaction of its own, whose answer one of ours could otherwise meet.
        TryWaitFor(windowsEvent, set: false);
        WaitFor(InputBufferFull, set: false);
    }

    private byte Receive(byte register)
    {
        Send(ReadCommand, register);
        owesByte = true;
        WaitFor(OutputBufferFull, set: true);
        owesByte = false;
        return ports.ReadData();
    }

    private void Send(byte command, byte register)
    {
        ports.WriteCommand(command);
        WaitFor(InputBufferFull, set: false);
        ports.WriteData(register);
    }

    private void Send(byte command, byte register, byte value)
    {
        Send(command, register);
        WaitFor(InputBufferFull, set: false);
        ports.WriteData(value);
        WaitFor(InputBufferFull, set: false);
    }

    /// <summary>
    /// Reads away a byte nobody took. A byte that is waiting may be one Windows' own driver asked for in a transaction of
    /// its own, so its owner gets the usual wait to take it first, and many more when this protocol didn't ask for one
    /// on ports that driver uses.
    /// </summary>
    private void Drain()
    {
        for (var wait = 0; wait < (owesByte ? 1 : foreignByteWaits); wait++)
        {
            if (TryWaitFor(OutputBufferFull, set: false))
                return;
        }

        for (var count = 0; count < StaleBytesToDrain && (ReadStatus() & OutputBufferFull) != 0; count++)
            ports.ReadData();

        owesByte = false;
    }

    private void WaitFor(byte flag, bool set)
    {
        if (!TryWaitFor(flag, set))
            throw new TimeoutException("The embedded controller didn't answer in time.");
    }

    private bool TryWaitFor(byte flag, bool set)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            if (((ReadStatus() & flag) != 0) == set)
                return true;

            var waited = Stopwatch.GetTimestamp() - start;
            if (waited > waitTicks)
                return false;

            if (waited > BusyWaitTicks)
                Thread.Sleep(1);
        }
    }

    private byte ReadStatus() => status = ports.ReadStatus();
}
