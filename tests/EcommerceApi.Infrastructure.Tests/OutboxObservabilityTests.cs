using System.Globalization;
using System.Collections.Concurrent;
using EcommerceApi.Application.Abstractions;
using EcommerceApi.Application.Outbox;
using EcommerceApi.Infrastructure.Outbox;
using LL.Observabilidad;
using Microsoft.Extensions.Logging;
using Xunit;

namespace EcommerceApi.Infrastructure.Tests;

/// <summary>
/// Las transiciones del outbox se escriben por el paquete compartido: el
/// identificador va en el alcance y en la línea, y la carga no aparece en el
/// registro ni cuando la entrega va bien ni cuando falla. El apartado en muerto
/// sube a <c>Error</c> sin objeto excepción para poder alertar.
/// </summary>
public sealed class OutboxObservabilityTests
{
    private const string Canary = "carga-que-no-debe-salir";
    private const string Payload = "{\"canario\":\"" + Canary + "\"}";

    [Fact]
    public async Task PublishedMessage_LogsTheIdentifierAndNeverThePayload()
    {
        var recorder = new CapturingLoggerProvider();
        var publisher = CreatePublisher(recorder, new RecordingPublisher(), "msg-publicado");

        Assert.Equal(1, await publisher.PublishPendingAsync());

        var published = Assert.Single(
            recorder.Records,
            record => record.Message.Contains("publicado", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("msg-publicado", published.Message, StringComparison.Ordinal);
        Assert.Contains(
            published.Scopes,
            scope => scope is IEnumerable<KeyValuePair<string, object?>> values
                && values.Any(pair => pair.Key == Nombres.EtiquetaEvento
                    && Equals(pair.Value, "msg-publicado")));
        AssertNoCanary(recorder);
    }

    [Fact]
    public async Task FailedMessage_LogsTheExceptionTypeAndNeverThePayload()
    {
        var recorder = new CapturingLoggerProvider();
        var publisher = CreatePublisher(
            recorder,
            new FailingPublisher(new InvalidOperationException(Payload)),
            "msg-fallido");

        Assert.Equal(0, await publisher.PublishPendingAsync());

        var failed = Assert.Single(
            recorder.Records,
            record => record.Message.Contains("fallido", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(LogLevel.Warning, failed.Level);
        Assert.Contains("InvalidOperationException", failed.Message, StringComparison.Ordinal);
        Assert.Null(failed.Exception);
        AssertNoCanary(recorder);
    }

    [Fact]
    public async Task DeadLetteredMessage_LogsErrorWithoutTheExceptionObjectOrThePayload()
    {
        var recorder = new CapturingLoggerProvider();
        var publisher = CreatePublisher(
            recorder,
            new FailingPublisher(new InvalidOperationException(Payload)),
            "msg-muerto",
            attempts: OutboxPublisher.MaxAttempts - 1);

        Assert.Equal(0, await publisher.PublishPendingAsync());

        var deadLettered = Assert.Single(
            recorder.Records,
            record => record.Message.Contains("apartado en muerto", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(LogLevel.Error, deadLettered.Level);
        Assert.Contains("msg-muerto", deadLettered.Message, StringComparison.Ordinal);
        Assert.Contains(OutboxPublisher.MaxAttempts.ToString(CultureInfo.InvariantCulture), deadLettered.Message, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", deadLettered.Message, StringComparison.Ordinal);
        Assert.Null(deadLettered.Exception);
        Assert.Contains(
            deadLettered.Scopes,
            scope => scope is IEnumerable<KeyValuePair<string, object?>> values
                && values.Any(pair => pair.Key == Nombres.EtiquetaEvento
                    && Equals(pair.Value, "msg-muerto")));
        AssertNoCanary(recorder);
    }

    /// <summary>
    /// La carga se busca en todo lo que un logger puede volcar: el mensaje
    /// formateado, el objeto excepción (que imprime su mensaje y su pila) y los
    /// valores de los alcances.
    /// </summary>
    private static void AssertNoCanary(CapturingLoggerProvider recorder)
    {
        Assert.DoesNotContain(
            recorder.Records,
            record => record.Message.Contains(Canary, StringComparison.Ordinal)
                || (record.Exception?.ToString().Contains(Canary, StringComparison.Ordinal) ?? false)
                || record.Scopes.Any(scope => Describe(scope).Contains(Canary, StringComparison.Ordinal)));
    }

    private static string Describe(object? scope) => scope switch
    {
        null => string.Empty,
        IEnumerable<KeyValuePair<string, object?>> values =>
            string.Join("; ", values.Select(pair => $"{pair.Key}={pair.Value}")),
        _ => scope.ToString() ?? string.Empty,
    };

    private static OutboxPublisher CreatePublisher(
        CapturingLoggerProvider recorder,
        IEventPublisher sink,
        string messageId,
        int attempts = 0)
    {
        return new OutboxPublisher(
            new StubStore(messageId, attempts),
            sink,
            TimeProvider.System,
            new RegistroDeEventos(recorder.For<RegistroDeEventos>()),
            recorder.For<OutboxPublisher>());
    }

    private sealed record LogRecord(
        LogLevel Level,
        string Message,
        Exception? Exception,
        IReadOnlyList<object?> Scopes);

    private sealed class StubStore(string messageId, int attempts) : IOutboxStore
    {
        private readonly PendingOutboxMessage _message = new(
            1,
            messageId,
            "order.created",
            Payload,
            DateTime.UtcNow,
            attempts);

        public Task<IReadOnlyList<PendingOutboxMessage>> GetPendingAsync(
            int maxMessages,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PendingOutboxMessage>>([_message]);

        public Task MarkProcessedAsync(
            long id,
            DateTime processedAt,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task MarkFailedAsync(
            long id,
            int attempts,
            string errorMessage,
            bool deadLetter,
            DateTime now,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingPublisher : IEventPublisher
    {
        public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FailingPublisher(Exception error) : IEventPublisher
    {
        public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken = default) =>
            throw error;
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly AsyncLocal<Stack<object?>?> _scopes = new();

        public ConcurrentQueue<LogRecord> Records { get; } = new();

        public ILogger<T> For<T>() where T : class =>
            new CapturingLogger<T>(Records, _scopes);

        public ILogger CreateLogger(string categoryName) =>
            new CapturingLogger<object>(Records, _scopes);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger<T>(
            ConcurrentQueue<LogRecord> records,
            AsyncLocal<Stack<object?>?> scopes) : ILogger<T>
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull
            {
                var stack = scopes.Value ??= new Stack<object?>();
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
                records.Enqueue(new LogRecord(
                    logLevel,
                    formatter(state, exception),
                    exception,
                    scopes.Value?.ToArray() ?? []));
            }

            private sealed class Scope(Stack<object?> stack) : IDisposable
            {
                public void Dispose() => stack.TryPop(out _);
            }
        }
    }
}
