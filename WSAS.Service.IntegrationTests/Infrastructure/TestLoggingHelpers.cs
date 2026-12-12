using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace WSAS.Service.IntegrationTests.Infrastructure;

internal sealed class ExceptionCapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<Exception> LoggedExceptions { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(LoggedExceptions);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(ConcurrentQueue<Exception> loggedExceptions) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                loggedExceptions.Enqueue(exception);
            }
        }
    }
}

internal sealed class RecordingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, int EventId, string Message)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new RecordingLogger(Entries);

    public void Dispose()
    {
    }

    private sealed class RecordingLogger(ConcurrentQueue<(LogLevel Level, int EventId, string Message)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            entries.Enqueue((logLevel, eventId.Id, formatter(state, exception)));
        }
    }
}
