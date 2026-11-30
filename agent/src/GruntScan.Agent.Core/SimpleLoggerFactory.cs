using Microsoft.Extensions.Logging;

namespace GruntScan.Agent;

/// <summary>
/// Loggers that hand each message from <paramref name="minLevel"/> up to <paramref name="write"/>
/// (Windows: the Event Log, headless: the console) — no logging framework to ship.
/// </summary>
public sealed class SimpleLoggerFactory(LogLevel minLevel, Action<LogLevel, string, string, Exception?> write) : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, minLevel, write);

    public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

    public void Dispose()
    {
    }

    private sealed class Logger(string category, LogLevel minLevel, Action<LogLevel, string, string, Exception?> write) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= minLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
