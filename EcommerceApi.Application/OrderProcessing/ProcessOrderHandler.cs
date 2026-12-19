using System.Text.Json;
using EcommerceApi.Application.Abstractions;
using EcommerceApi.Contracts;

namespace EcommerceApi.Application.OrderProcessing;

public sealed record ProcessOrderResult(bool Processed, bool Duplicate, IReadOnlyList<string> Errors)
{
    public bool Succeeded => Processed || Duplicate;

    public static ProcessOrderResult Accepted() => new(true, false, []);

    public static ProcessOrderResult AlreadyProcessed() => new(false, true, []);

    public static ProcessOrderResult Rejected(params string[] errors) => new(false, false, errors);
}

public interface IProcessOrderHandler
{
    Task<ProcessOrderResult> HandleAsync(
        string messageId,
        string payload,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Consumer-side use case for <c>OrderCreatedV1</c>. It is transport agnostic: the
/// Azure Function only deserializes the Service Bus message and delegates here.
/// Idempotency is keyed on the broker message id, because Service Bus guarantees
/// at-least-once delivery.
/// </summary>
public sealed class ProcessOrderHandler : IProcessOrderHandler
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IProcessedMessageStore _processedMessages;
    private readonly TimeProvider _clock;
    private readonly IReadOnlyList<IOrderMessageRule> _rules;

    public ProcessOrderHandler(
        IProcessedMessageStore processedMessages,
        TimeProvider clock,
        IEnumerable<IOrderMessageRule> rules)
    {
        _processedMessages = processedMessages;
        _clock = clock;
        ArgumentNullException.ThrowIfNull(rules);
        _rules = rules.ToArray();
        if (_rules.Count == 0)
        {
            throw new ArgumentException("At least one order message rule is required.", nameof(rules));
        }
    }

    public async Task<ProcessOrderResult> HandleAsync(
        string messageId,
        string payload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return ProcessOrderResult.Rejected("The broker message id is required.");
        }

        if (string.IsNullOrWhiteSpace(payload))
        {
            return ProcessOrderResult.Rejected("The message body is required.");
        }

        OrderCreatedV1? message;

        try
        {
            message = JsonSerializer.Deserialize<OrderCreatedV1>(payload, SerializerOptions);
        }
        catch (JsonException)
        {
            return ProcessOrderResult.Rejected("The message body is not valid JSON for order.created.v1.");
        }

        if (message is null)
        {
            return ProcessOrderResult.Rejected("The message body is empty.");
        }

        var validationErrors = _rules.SelectMany(rule => rule.Validate(message, messageId)).ToList();
        if (validationErrors.Count > 0)
        {
            return ProcessOrderResult.Rejected([.. validationErrors]);
        }

        if (await _processedMessages.ExistsAsync(messageId, cancellationToken))
        {
            return ProcessOrderResult.AlreadyProcessed();
        }

        await _processedMessages.MarkProcessedAsync(
            messageId,
            _clock.GetUtcNow().UtcDateTime,
            cancellationToken);

        return ProcessOrderResult.Accepted();
    }
}
