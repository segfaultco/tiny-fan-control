using Microsoft.Extensions.Logging;

namespace TinyFanControl.Hardware.Tests;

/// <summary>A logger that keeps the level of every message, for tests that check what was logged.</summary>
internal sealed class LogRecorder : ILogger
{
    public List<LogLevel> Levels { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Levels.Add(logLevel);
}
