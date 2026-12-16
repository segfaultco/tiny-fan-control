namespace TinyFanControl.Ipc;

/// <summary>The service couldn't be reached, or couldn't do what it was asked. The message says why, for the user.</summary>
public sealed class DaemonException(string message, Exception? innerException = null) : Exception(message, innerException);
