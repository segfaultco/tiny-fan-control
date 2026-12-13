using System.Diagnostics;

namespace FanControl.Hardware.Ec.Transport;

/// <summary>The embedded controller's two I/O ports: status and command at 0x66, data at 0x62.</summary>
internal interface IEcPorts : IDisposable
{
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
/// Windows' own driver talks to the same ports and doesn't take <see cref="IEcBusLock"/>, so a transaction can meet one
/// of its own. Transactions are kept short, and one that doesn't complete is tried again. Two things keep out of its way:
/// a transaction waits while the controller has an event for Windows to collect (<c>SCI_EVT</c>), and a byte waiting in
/// the output buffer is read away at once only when this protocol asked for it; anyone else's is left to its owner for
/// much longer than any reader waits.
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

    /// <summary>How many of the usual waits a byte this protocol didn't ask for is left to its owner.</summary>
    private const int ForeignByteWaits = 10;

    private readonly IEcPorts ports;
    private readonly IEcBusLock busLock;
    private readonly long waitTicks;

    private bool disposed;

    /// <summary>Whether a read of this protocol's was cut short before its byte came, so a waiting byte may be its own.</summary>
    private bool owesByte;

    /// <param name="ports">The controller's ports.</param>
    /// <param name="busLock">Taken for each transaction.</param>
    /// <param name="wait">How long the controller may take to take or give a byte.</param>
    public EcProtocol(IEcPorts ports, IEcBusLock busLock, TimeSpan wait)
    {
        this.ports = ports;
        this.busLock = busLock;
        waitTicks = (long)(wait.TotalSeconds * Stopwatch.Frequency);
    }

    public byte Read(byte register) => Run(register, 0, isWrite: false);

    public void Write(byte register, byte value) => Run(register, value, isWrite: true);

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        ports.Dispose();
        busLock.Dispose();
    }

    private byte Run(byte register, byte value, bool isWrite)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        for (var attempt = 1; ; attempt++)
        {
            busLock.Enter();
            try
            {
                Drain();
                if (isWrite)
                {
                    Send(WriteCommand, register, value);
                    return value;
                }

                Send(ReadCommand, register);
                owesByte = true;
                WaitFor(OutputBufferFull, set: true);
                owesByte = false;
                return ports.ReadData();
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

    private void Send(byte command, byte register)
    {
        // Windows collects an event with a transaction of its own, whose answer one of ours could otherwise meet.
        TryWaitFor(EventPending, set: false);
        WaitFor(InputBufferFull, set: false);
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
    /// its own, so its owner gets the usual wait to take it first, and many more when this protocol didn't ask for one.
    /// </summary>
    private void Drain()
    {
        for (var wait = 0; wait < (owesByte ? 1 : ForeignByteWaits); wait++)
        {
            if (TryWaitFor(OutputBufferFull, set: false))
                return;
        }

        for (var count = 0; count < StaleBytesToDrain && (ports.ReadStatus() & OutputBufferFull) != 0; count++)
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
        for (var spins = 0; ; spins++)
        {
            if (((ports.ReadStatus() & flag) != 0) == set)
                return true;

            if (Stopwatch.GetTimestamp() - start > waitTicks)
                return false;

            if (spins > 16)
                Thread.Yield();
        }
    }
}
