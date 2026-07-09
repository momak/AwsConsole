using AwsSqs.Core.Models;

namespace AwsSqs.Core;

public interface ISqsService
{
    Task<IReadOnlyList<QueueInfo>> ListQueuesAsync(string? prefix = null, CancellationToken ct = default);

    /// <summary>
    /// Non-destructively peeks up to <paramref name="maxMessages"/> messages (loops internally since
    /// SQS caps a single call at 10; best-effort dedupe by MessageId since VisibilityTimeout=0 peeks
    /// don't guarantee new messages on each call).
    /// </summary>
    Task<IReadOnlyList<SqsMessage>> PeekMessagesAsync(string queueUrl, int maxMessages = 10, CancellationToken ct = default);

    Task CreateQueueAsync(string name, bool fifo = false, bool contentBasedDedup = false,
        IDictionary<string, string>? attributes = null, CancellationToken ct = default);

    Task DeleteQueueAsync(string queueUrl, CancellationToken ct = default);

    /// <summary>Deletes the queue and saves its attributes so it can be restored.</summary>
    Task<string> DisableQueueAsync(string queueUrl, CancellationToken ct = default);

    /// <summary>Re-creates a previously disabled queue from the saved snapshot file.</summary>
    Task EnableQueueAsync(string nameOrUrl, IDictionary<string, string>? overrides = null, CancellationToken ct = default);

    /// <summary>
    /// Sends a message to the queue. For FIFO queues, <paramref name="messageGroupId"/> is required
    /// by SQS; if omitted a default group ("default") is used so sends don't fail.
    /// </summary>
    Task SendMessageAsync(string queueUrl, string body,
        IDictionary<string, string>? attributes = null,
        string? messageGroupId = null,
        CancellationToken ct = default);
}
