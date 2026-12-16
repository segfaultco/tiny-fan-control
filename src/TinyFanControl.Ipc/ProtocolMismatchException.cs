namespace TinyFanControl.Ipc;

/// <summary>The other end speaks another protocol version: the app and the service were not updated together.</summary>
public sealed class ProtocolMismatchException(string message) : IOException(message);
