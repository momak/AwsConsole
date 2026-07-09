namespace AwsSqs.Core.Models;

public sealed class SqsMessage
{
    public required string MessageId { get; init; }
    public required string Body { get; init; }
    public int ReceiveCount { get; init; }
    public DateTimeOffset? SentAt { get; init; }

    /// <summary>SQS message attributes (custom, user-supplied) — name/value as strings.</summary>
    public IReadOnlyDictionary<string, string> MessageAttributes { get; init; } = new Dictionary<string, string>();
}