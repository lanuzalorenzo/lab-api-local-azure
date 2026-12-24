using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace EcommerceApi.Tests;

internal sealed record LogRecord(
    string Category,
    LogLevel Level,
    string Message,
    Exception? Exception,
    IReadOnlyList<object?> Scopes);

internal sealed class RecordingLoggerProvider : ILoggerProvider
{
    private readonly AsyncLocal<Stack<object?>?> _scopes = new();

    public ConcurrentQueue<LogRecord> Records { get; } = new();

    public ILogger CreateLogger(string categoryName) =>
        new RecordingLogger(categoryName, Records, _scopes);

    public void Dispose()
    {
    }

    private sealed class RecordingLogger : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<LogRecord> _records;
        private readonly AsyncLocal<Stack<object?>?> _scopes;

        public RecordingLogger(
            string category,
            ConcurrentQueue<LogRecord> records,
            AsyncLocal<Stack<object?>?> scopes)
        {
            _category = category;
            _records = records;
            _scopes = scopes;
        }

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            var stack = _scopes.Value ??= new Stack<object?>();
            stack.Push(state);
            return new Scope(stack);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _records.Enqueue(new LogRecord(
                _category,
                logLevel,
                formatter(state, exception),
                exception,
                _scopes.Value?.ToArray() ?? Array.Empty<object?>()));
        }

        private sealed class Scope : IDisposable
        {
            private readonly Stack<object?> _stack;

            public Scope(Stack<object?> stack) => _stack = stack;

            public void Dispose() => _stack.TryPop(out _);
        }
    }
}
