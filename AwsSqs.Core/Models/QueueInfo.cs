namespace AwsSqs.Core.Models;

public sealed class QueueInfo
{
    public required string Name { get; init; }
    public required string Url { get; init; }
    public int? ApproximateMessageCount { get; init; }
}
