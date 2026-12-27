using EcommerceApi.Application.Abstractions;
using EcommerceApi.Application.Outbox;
using LL.Observabilidad;
using Microsoft.Extensions.Logging;

namespace EcommerceApi.Infrastructure.Outbox;

/// <summary>
/// Publishes pending outbox rows and records the delivery outcome. It is separated
/// from the hosted service so the retry and dead-letter behaviour can be tested
/// without a timer. Published and failed transitions are written by
/// <see cref="RegistroDeEventos"/>; a dead-letter is elevated to <c>Error</c> with
/// the API logger, without the exception object, so it can raise an alert. Neither
/// line receives the payload.
/// </summary>
public sealed partial class OutboxPublisher
{
    public const int MaxAttempts = 5;
    public const int BatchSize = 20;

    private readonly IOutboxStore _store;
    private readonly IEventPublisher _publisher;
    private readonly TimeProvider _clock;
    private readonly RegistroDeEventos _registro;
    private readonly ILogger<OutboxPublisher> _logger;

    public OutboxPublisher(
        IOutboxStore store,
        IEventPublisher publisher,
        TimeProvider clock,
        RegistroDeEventos registro,
        ILogger<OutboxPublisher> logger)
    {
        _store = store;
        _publisher = publisher;
        _clock = clock;
        _registro = registro;
        _logger = logger;
    }

    public async Task<int> PublishPendingAsync(CancellationToken cancellationToken = default)
    {
        var pending = await _store.GetPendingAsync(BatchSize, cancellationToken);
        var published = 0;

        foreach (var message in pending)
        {
            using var alcance = _registro.Alcance(message.MessageId);

            try
            {
                await _publisher.PublishAsync(
                    new OutboxMessage(
                        message.MessageId,
                        message.Type,
                        message.Payload,
                        message.OccurredAt),
                    cancellationToken);

                await _store.MarkProcessedAsync(
                    message.Id,
                    _clock.GetUtcNow().UtcDateTime,
                    cancellationToken);

                _registro.Publicado(message.MessageId, message.Type);
                published++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var attempts = message.Attempts + 1;
                var deadLetter = attempts >= MaxAttempts;

                _registro.Fallido(message.MessageId, exception, message.Type);
                if (deadLetter)
                {
                    LogMuerto(
                        _logger,
                        message.MessageId,
                        message.Type,
                        attempts,
                        exception.GetType().Name);
                }

                await _store.MarkFailedAsync(
                    message.Id,
                    attempts,
                    exception.Message,
                    deadLetter,
                    _clock.GetUtcNow().UtcDateTime,
                    cancellationToken);
            }
        }

        return published;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Evento {Evento} apartado en muerto: {Tipo} (intento {Intento}); {Error}.")]
    private static partial void LogMuerto(ILogger logger, string evento, string tipo, int intento, string error);
}
