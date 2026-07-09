using System.Text;
using Amazon;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using AwsSqs.Core.Models;
using Microsoft.Extensions.Options;

namespace AwsSqs.Core;

public sealed class SqsService : ISqsService, IDisposable
{
    private static readonly HashSet<string> ReadOnlyAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "QueueArn", "ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible",
        "ApproximateNumberOfMessagesDelayed", "CreatedTimestamp", "LastModifiedTimestamp", "Policy"
    };

    private readonly AmazonSQSClient _client;
    private readonly SqsSettings _settings;

    public SqsService(IOptions<SqsSettings> options)
    {
        _settings = options.Value;

        bool usingLocalStack = !string.IsNullOrWhiteSpace(_settings.EndpointUrl);

        var config = new AmazonSQSConfig
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(_settings.Region),
            AuthenticationRegion = _settings.Region
        };

        if (usingLocalStack)
        {
            // Suppress IMDS fallback and clear any ambient credentials — only
            // needed when pointing at LocalStack, since these would otherwise
            // interfere with normal AWS behaviour (real profiles, EC2/ECS roles).
            Environment.SetEnvironmentVariable("AWS_SESSION_TOKEN", null);
            Environment.SetEnvironmentVariable("AWS_PROFILE", null);
            Environment.SetEnvironmentVariable("AWS_EC2_METADATA_DISABLED", "true");
            Environment.SetEnvironmentVariable("AWS_ENDPOINT_URL", _settings.EndpointUrl);

            config.ServiceURL = _settings.EndpointUrl;
            config.UseHttp = _settings.EndpointUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        }

        // With an access key configured, use it directly (LocalStack's "test"/"test",
        // or a real AWS key if you must). Otherwise fall back to the SDK's default
        // credential chain — picks up ~/.aws/credentials, env vars, or an IAM role.
        AWSCredentials credentials = string.IsNullOrWhiteSpace(_settings.AccessKey)
            ? FallbackCredentialsFactory.GetCredentials()
            : new BasicAWSCredentials(_settings.AccessKey, _settings.SecretKey);

        _client = new AmazonSQSClient(credentials, config);
    }

    // ── List ────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<QueueInfo>> ListQueuesAsync(string? prefix = null, CancellationToken ct = default)
    {
        var request = new ListQueuesRequest();
        if (!string.IsNullOrWhiteSpace(prefix))
            request.QueueNamePrefix = prefix;

        var response = await _client.ListQueuesAsync(request, ct);
        var urls = response.QueueUrls ?? [];

        var result = new List<QueueInfo>(urls.Count);
        foreach (var url in urls.OrderBy(u => u))
        {
            var name = ExtractName(url);

            // Attempt to read the approximate message count from attributes.
            int? count = null;
            try
            {
                var attrs = await _client.GetQueueAttributesAsync(new GetQueueAttributesRequest
                {
                    QueueUrl = url,
                    AttributeNames = ["ApproximateNumberOfMessages"]
                }, ct);

                if (attrs.Attributes.TryGetValue("ApproximateNumberOfMessages", out var raw) &&
                    int.TryParse(raw, out var n))
                {
                    count = n;
                }
            }
            catch { /* best-effort */ }

            result.Add(new QueueInfo { Name = name, Url = url, ApproximateMessageCount = count });
        }

        return result;
    }

    // ── Peek ────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<SqsMessage>> PeekMessagesAsync(
        string queueUrl, int maxMessages = 10, CancellationToken ct = default)
    {
        maxMessages = Math.Clamp(maxMessages, 1, 1000);

        var seen = new HashSet<string>();
        var results = new List<SqsMessage>();

        // SQS caps a single ReceiveMessage call at 10. To get a bigger pool we
        // loop several calls (VisibilityTimeout=0 keeps it non-destructive) and
        // dedupe by MessageId. This is best-effort: with VisibilityTimeout=0,
        // SQS may return the same messages again rather than new ones — there's
        // no true "next page" for a peek. We stop early once we stop seeing
        // anything new, or once two consecutive empty/no-new-message reads happen.
        int consecutiveNoProgress = 0;

        while (results.Count < maxMessages && consecutiveNoProgress < 3)
        {
            var batchSize = Math.Min(10, maxMessages - results.Count);

            var response = await _client.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queueUrl,
                MaxNumberOfMessages = batchSize,
                VisibilityTimeout = 0,
                WaitTimeSeconds = 0,
                MessageAttributeNames = ["All"],
                AttributeNames = ["All"]
            }, ct);

            var messages = response.Messages ?? [];
            if (messages.Count == 0)
            {
                consecutiveNoProgress++;
                continue;
            }

            bool progressed = false;
            foreach (var m in messages)
            {
                if (!seen.Add(m.MessageId)) continue;
                progressed = true;

                DateTimeOffset? sentAt = null;
                if (m.Attributes.TryGetValue("SentTimestamp", out var ts) && long.TryParse(ts, out var ms))
                    sentAt = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();

                int.TryParse(
                    m.Attributes.GetValueOrDefault("ApproximateReceiveCount", "0"),
                    out var receiveCount);

                var msgAttrs = (m.MessageAttributes ?? [])
                    .ToDictionary(kv => kv.Key, kv => kv.Value.StringValue ?? "");

                results.Add(new SqsMessage
                {
                    MessageId = m.MessageId,
                    Body = m.Body,
                    SentAt = sentAt,
                    ReceiveCount = receiveCount,
                    MessageAttributes = msgAttrs
                });

                if (results.Count >= maxMessages) break;
            }

            consecutiveNoProgress = progressed ? 0 : consecutiveNoProgress + 1;
        }

        return results;
    }

    // ── Create ──────────────────────────────────────────────────────────────

    public async Task CreateQueueAsync(
        string name, bool fifo = false, bool contentBasedDedup = false,
        IDictionary<string, string>? attributes = null, CancellationToken ct = default)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        bool isFifo = fifo || name.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase);
        if (isFifo) attrs["FifoQueue"] = "true";
        if (contentBasedDedup) attrs["ContentBasedDeduplication"] = "true";
        if (attributes is not null)
            foreach (var kv in attributes) attrs[kv.Key] = kv.Value;

        await _client.CreateQueueAsync(new CreateQueueRequest
        {
            QueueName = name,
            Attributes = attrs.Count == 0 ? null : attrs
        }, ct);
    }

    // ── Delete ──────────────────────────────────────────────────────────────

    public async Task DeleteQueueAsync(string queueUrl, CancellationToken ct = default)
    {
        var url = await ResolveUrlAsync(queueUrl, ct);
        await _client.DeleteQueueAsync(new DeleteQueueRequest { QueueUrl = url }, ct);
    }

    // ── Disable / Enable ────────────────────────────────────────────────────

    public async Task<string> DisableQueueAsync(string queueUrl, CancellationToken ct = default)
    {
        var url = await ResolveUrlAsync(queueUrl, ct);
        var name = ExtractName(url);

        var snapshot = await GetAllAttributesAsync(url, ct);
        var path = SnapshotPath(name);
        await File.WriteAllTextAsync(path, SerializeAttrs(snapshot), ct);

        await _client.DeleteQueueAsync(new DeleteQueueRequest { QueueUrl = url }, ct);
        return path;
    }

    public async Task EnableQueueAsync(
        string nameOrUrl, IDictionary<string, string>? overrides = null, CancellationToken ct = default)
    {
        // Already exists? Nothing to do.
        if (await ExistsAsync(nameOrUrl, ct)) return;

        var name = ExtractName(nameOrUrl);
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var path = SnapshotPath(name);
        if (File.Exists(path))
        {
            foreach (var (k, v) in DeserializeAttrs(await File.ReadAllTextAsync(path, ct)))
                if (!ReadOnlyAttributes.Contains(k)) attrs[k] = v;
        }

        if (overrides is not null)
            foreach (var kv in overrides) attrs[kv.Key] = kv.Value;

        if (name.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase))
            attrs["FifoQueue"] = "true";

        await _client.CreateQueueAsync(new CreateQueueRequest
        {
            QueueName = name,
            Attributes = attrs.Count == 0 ? null : attrs
        }, ct);
    }

    // ── Send ────────────────────────────────────────────────────────────────

    public async Task SendMessageAsync(string queueUrl, string body,
        IDictionary<string, string>? attributes = null,
        string? messageGroupId = null,
        CancellationToken ct = default)
    {
        var request = new SendMessageRequest
        {
            QueueUrl = queueUrl,
            MessageBody = body
        };

        if (attributes is not null && attributes.Count > 0)
        {
            request.MessageAttributes = attributes.ToDictionary(
                kv => kv.Key,
                kv => new MessageAttributeValue { DataType = "String", StringValue = kv.Value });
        }

        // FIFO queues require MessageGroupId. Detect by name/URL suffix.
        bool isFifo = queueUrl.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase);
        if (isFifo)
        {
            request.MessageGroupId = string.IsNullOrWhiteSpace(messageGroupId) ? "default" : messageGroupId;

            // Only set if the queue doesn't have ContentBasedDeduplication enabled; SQS will
            // reject the send if dedup ID is missing and content-based dedup is off. Always
            // supplying one is harmless when content-based dedup is on (it's ignored).
            request.MessageDeduplicationId = Guid.NewGuid().ToString("N");
        }

        await _client.SendMessageAsync(request, ct);
    }

    // ── Internal helpers ────────────────────────────────────────────────────

    private async Task<string> ResolveUrlAsync(string nameOrUrl, CancellationToken ct)
    {
        if (nameOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            nameOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return nameOrUrl;

        var list = await _client.ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = nameOrUrl }, ct);
        var match = (list.QueueUrls ?? [])
            .FirstOrDefault(u => string.Equals(ExtractName(u), nameOrUrl, StringComparison.OrdinalIgnoreCase));

        if (match is null)
            throw new QueueDoesNotExistException($"Queue '{nameOrUrl}' does not exist.");

        return match;
    }

    private async Task<bool> ExistsAsync(string nameOrUrl, CancellationToken ct)
    {
        try { await ResolveUrlAsync(nameOrUrl, ct); return true; }
        catch (QueueDoesNotExistException) { return false; }
    }

    private async Task<Dictionary<string, string>> GetAllAttributesAsync(string url, CancellationToken ct)
    {
        var resp = await _client.GetQueueAttributesAsync(new GetQueueAttributesRequest
        {
            QueueUrl = url,
            AttributeNames = ["All"]
        }, ct);
        return new Dictionary<string, string>(resp.Attributes, StringComparer.OrdinalIgnoreCase);
    }

    private static string ExtractName(string url) => url[(url.LastIndexOf('/') + 1)..];

    private static string SnapshotPath(string name) =>
        Path.Combine(Path.GetTempPath(), $"sqs-attrs-{SafeFileName(name)}.json");

    private static string SafeFileName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(invalid.Contains(c) ? '_' : c);
        return sb.ToString();
    }

    private static string SerializeAttrs(Dictionary<string, string> attrs)
    {
        var sb = new StringBuilder().Append('{');
        bool first = true;
        foreach (var (k, v) in attrs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(k.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"')
              .Append(':')
              .Append('"').Append(v.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
        }
        return sb.Append('}').ToString();
    }

    private static Dictionary<string, string> DeserializeAttrs(string json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        while (i < json.Length)
        {
            int ks = json.IndexOf('"', i); if (ks < 0) break;
            int ke = json.IndexOf('"', ks + 1);
            var key = json.Substring(ks + 1, ke - ks - 1);
            int col = json.IndexOf(':', ke);
            int vs = json.IndexOf('"', col);
            int ve = json.IndexOf('"', vs + 1);
            result[key] = json.Substring(vs + 1, ve - vs - 1);
            i = ve + 1;
        }
        return result;
    }

    public void Dispose() => _client.Dispose();
}