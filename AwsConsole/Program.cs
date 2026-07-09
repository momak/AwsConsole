using System.Text;
using Amazon;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;

namespace AwsConsole;

internal static class Program
{
    // Attributes that the AWS SDK does not accept as user-supplied on
    // CreateQueue. We strip these from the snapshot before re-creating a
    // disabled queue.
    private static readonly HashSet<string> ReadOnlyAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "QueueArn",
        "ApproximateNumberOfMessages",
        "ApproximateNumberOfMessagesNotVisible",
        "ApproximateNumberOfMessagesDelayed",
        "CreatedTimestamp",
        "LastModifiedTimestamp",
        "Policy"
    };

    private static async Task<int> Main(string[] args)
    {
        // LocalStack: clear any session token / profile that might confuse the SDK.
        // Also disable IMDS so the SDK cannot fall back to the real AWS metadata
        // service. These MUST be set before the first AWS SDK type is referenced
        // because the SDK caches credential chain state in static initializers.
        Environment.SetEnvironmentVariable("AWS_SESSION_TOKEN", null);
        Environment.SetEnvironmentVariable("AWS_PROFILE", null);
        Environment.SetEnvironmentVariable("AWS_EC2_METADATA_DISABLED", "true");

        var endpoint = Environment.GetEnvironmentVariable("AWS_ENDPOINT_URL") ?? "http://localhost:4566";
        var region = Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-2";
        var accessKey = Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID") ?? "test";
        var secretKey = Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY") ?? "test";

        // AWSSDK v4's SQS endpoint resolver reads the AWS_ENDPOINT_URL
        // environment variable in addition to the ServiceURL config. Setting
        // it ensures the resolver routes requests to LocalStack instead of
        // the real AWS endpoint.
        Environment.SetEnvironmentVariable("AWS_ENDPOINT_URL", endpoint);

        var config = new AmazonSQSConfig
        {
            ServiceURL = endpoint,
            RegionEndpoint = RegionEndpoint.GetBySystemName(region),
            UseHttp = endpoint.StartsWith("http://"),
            AuthenticationRegion = region
        };

        var credentials = new BasicAWSCredentials(accessKey, secretKey);
        var client = new AmazonSQSClient(credentials, config);

        // If startup args were supplied, run that single command and exit (original behaviour).
        if (args.Length > 0)
        {
            return await RunCommandAsync(client, args);
        }

        // No args -> interactive REPL.
        Console.WriteLine($"AwsConsole — connected to {endpoint} ({region})");
        Console.WriteLine("Type 'help' for available commands, 'exit' to quit.");
        Console.WriteLine();

        while (true)
        {
            Console.Write("> ");
            var line = Console.ReadLine();

            // Ctrl+C / Ctrl+D / piped EOF
            if (line is null)
                break;

            line = line.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            if (line.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("quit", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("q", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parts = SplitArgs(line);
            await RunCommandAsync(client, parts);
            Console.WriteLine();
        }

        return 0;
    }

    private static async Task<int> RunCommandAsync(AmazonSQSClient client, string[] args)
    {
        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        try
        {
            return command switch
            {
                "list" => await ListAsync(client, GetFlag(rest, "--prefix", "-p")),
                "ls" => await ListAsync(client, GetFlag(rest, "--prefix", "-p")),
                "browse" => await BrowseAsync(client),
                "b" => await BrowseAsync(client),
                "create" => await CreateAsync(client, rest),
                "new" => await CreateAsync(client, rest),
                "delete" => await DeleteAsync(client, rest),
                "rm" => await DeleteAsync(client, rest),
                "disable" => await DisableAsync(client, rest),
                "off" => await DisableAsync(client, rest),
                "enable" => await EnableAsync(client, rest),
                "on" => await EnableAsync(client, rest),
                "help" => PrintHelp(),
                "-h" => PrintHelp(),
                "--help" => PrintHelp(),
                _ => Fail($"Unknown command: {command}. Type 'help' for usage.")
            };
        }
        catch (QueueDoesNotExistException ex)
        {
            Console.WriteLine($"Error: queue not found. {ex.Message}");
            return 2;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    // Splits a line into tokens, honouring "quoted strings".
    private static string[] SplitArgs(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (var c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ' ' && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens.ToArray();
    }

    // ---- Commands -------------------------------------------------------

    private static async Task<int> ListAsync(AmazonSQSClient client, string? prefix)
    {
        var urls = await FetchQueueUrlsAsync(client, prefix);

        var label = prefix is null ? "(no filter)" : $"prefix='{prefix}'";
        Console.WriteLine($"Listing queues on {client.Config.ServiceURL} ({client.Config.RegionEndpoint.SystemName}), {label}...");
        Console.WriteLine();

        if (urls.Count == 0)
        {
            Console.WriteLine("(no queues found)");
            return 0;
        }

        Console.WriteLine($"Found {urls.Count} queue(s):");
        Console.WriteLine();
        foreach (var url in urls)
        {
            var name = url[(url.LastIndexOf('/') + 1)..];
            Console.WriteLine($"  {name}");
            Console.WriteLine($"    {url}");
        }
        return 0;
    }

    private static async Task<List<string>> FetchQueueUrlsAsync(AmazonSQSClient client, string? prefix)
    {
        var request = new ListQueuesRequest();
        if (!string.IsNullOrWhiteSpace(prefix))
            request.QueueNamePrefix = prefix;

        var response = await client.ListQueuesAsync(request);
        return (response.QueueUrls ?? new List<string>()).OrderBy(u => u).ToList();
    }

    private static async Task<int> BrowseAsync(AmazonSQSClient client)
    {
        var urls = await FetchQueueUrlsAsync(client, prefix: null);

        if (urls.Count == 0)
        {
            Console.WriteLine("No queues found.");
            return 0;
        }

        Console.WriteLine($"Queues on {client.Config.ServiceURL}:");
        Console.WriteLine();
        for (int i = 0; i < urls.Count; i++)
        {
            var name = urls[i][(urls[i].LastIndexOf('/') + 1)..];
            Console.WriteLine($"  {i + 1}. {name}");
        }

        Console.WriteLine();
        Console.Write("Pick a queue number (or q to quit): ");
        var input = Console.ReadLine()?.Trim();

        if (string.IsNullOrEmpty(input) || input.Equals("q", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Cancelled.");
            return 0;
        }

        if (!int.TryParse(input, out int choice) || choice < 1 || choice > urls.Count)
        {
            Console.WriteLine($"Invalid choice '{input}'.");
            return 1;
        }

        var selectedUrl = urls[choice - 1];
        var selectedName = selectedUrl[(selectedUrl.LastIndexOf('/') + 1)..];
        Console.WriteLine();
        Console.WriteLine($"Messages in '{selectedName}':");
        Console.WriteLine(new string('-', 60));

        return await PeekMessagesAsync(client, selectedUrl);
    }

    private static async Task<int> PeekMessagesAsync(AmazonSQSClient client, string queueUrl)
    {
        // VisibilityTimeout=0 means messages become visible again immediately —
        // we are peeking, not consuming.
        var response = await client.ReceiveMessageAsync(new ReceiveMessageRequest
        {
            QueueUrl = queueUrl,
            MaxNumberOfMessages = 10,
            VisibilityTimeout = 0,
            WaitTimeSeconds = 0,
            MessageAttributeNames = new List<string> { "All" },
            AttributeNames = new List<string> { "All" }
        });

        var messages = response.Messages ?? new List<Message>();

        if (messages.Count == 0)
        {
            Console.WriteLine("(queue is empty)");
            return 0;
        }

        Console.WriteLine($"Showing {messages.Count} message(s) (up to 10):");
        Console.WriteLine();

        for (int i = 0; i < messages.Count; i++)
        {
            var msg = messages[i];
            Console.WriteLine($"--- Message {i + 1} ---");
            Console.WriteLine($"  MessageId : {msg.MessageId}");

            if (msg.Attributes.TryGetValue("SentTimestamp", out var ts) &&
                long.TryParse(ts, out var ms))
            {
                var sent = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
                Console.WriteLine($"  Sent      : {sent:yyyy-MM-dd HH:mm:ss zzz}");
            }

            if (msg.Attributes.TryGetValue("ApproximateReceiveCount", out var rc))
                Console.WriteLine($"  Received  : {rc}x");

            Console.WriteLine($"  Body      :");
            Console.WriteLine(msg.Body);
            Console.WriteLine();
        }

        return 0;
    }

    private static async Task<int> CreateAsync(AmazonSQSClient client, string[] args)
    {
        var name = args.FirstOrDefault(a => !a.StartsWith("--"));
        if (string.IsNullOrWhiteSpace(name))
        {
            Console.WriteLine("Error: 'create' requires a queue name.");
            Console.WriteLine("Usage: create <name> [--fifo] [--attribute Key=Value]...");
            return 1;
        }

        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool isFifo = name.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase) || HasFlag(args, "--fifo");
        if (isFifo) attrs["FifoQueue"] = "true";
        if (HasFlag(args, "--content-based-dedup")) attrs["ContentBasedDeduplication"] = "true";

        foreach (var kv in GetAttributes(args))
        {
            attrs[kv.Key] = kv.Value;
        }

        Console.WriteLine($"Creating queue '{name}'...");
        var response = await client.CreateQueueAsync(new CreateQueueRequest
        {
            QueueName = name,
            Attributes = attrs.Count == 0 ? null : attrs
        });

        Console.WriteLine($"  {response.QueueUrl}");
        return 0;
    }

    private static async Task<int> DeleteAsync(AmazonSQSClient client, string[] args)
    {
        var nameOrUrl = args.FirstOrDefault(a => !a.StartsWith("--"));
        if (string.IsNullOrWhiteSpace(nameOrUrl))
        {
            Console.WriteLine("Error: 'delete' requires a queue name or URL.");
            Console.WriteLine("Usage: delete <name|url>");
            return 1;
        }

        var url = await ResolveQueueUrlAsync(client, nameOrUrl);
        await client.DeleteQueueAsync(new DeleteQueueRequest { QueueUrl = url });
        Console.WriteLine($"Deleted {nameOrUrl}");
        Console.WriteLine($"  {url}");
        return 0;
    }

    private static async Task<int> DisableAsync(AmazonSQSClient client, string[] args)
    {
        var nameOrUrl = args.FirstOrDefault(a => !a.StartsWith("--"));
        if (string.IsNullOrWhiteSpace(nameOrUrl))
        {
            Console.WriteLine("Error: 'disable' requires a queue name or URL.");
            Console.WriteLine("Usage: disable <name|url>");
            return 1;
        }

        var url = await ResolveQueueUrlAsync(client, nameOrUrl);

        // Snapshot attributes so 'enable' can restore them.
        var snapshot = await GetAttributesAsync(client, url);
        var snapshotFile = Path.Combine(
            Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath(),
            $"sqs-attrs-{SafeFileName(nameOrUrl)}.json");
        await File.WriteAllTextAsync(snapshotFile, SerializeAttrs(snapshot));
        Console.WriteLine($"Snapshot saved to: {snapshotFile}");

        await client.DeleteQueueAsync(new DeleteQueueRequest { QueueUrl = url });
        Console.WriteLine($"Disabled (deleted) {nameOrUrl}");
        Console.WriteLine($"  {url}");
        Console.WriteLine($"Re-enable with: enable {nameOrUrl}");
        return 0;
    }

    private static async Task<int> EnableAsync(AmazonSQSClient client, string[] args)
    {
        var nameOrUrl = args.FirstOrDefault(a => !a.StartsWith("--"));
        if (string.IsNullOrWhiteSpace(nameOrUrl))
        {
            Console.WriteLine("Error: 'enable' requires a queue name or URL.");
            Console.WriteLine("Usage: enable <name|url> [--attribute Key=Value]...");
            return 1;
        }

        // If the queue already exists, do nothing.
        if (await QueueExistsAsync(client, nameOrUrl))
        {
            Console.WriteLine($"Queue already exists: {nameOrUrl}");
            return 0;
        }

        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 1) Try the on-disk snapshot written by 'disable'.
        var snapshotFile = Path.Combine(
            Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath(),
            $"sqs-attrs-{SafeFileName(nameOrUrl)}.json");
        if (File.Exists(snapshotFile))
        {
            var snap = DeserializeAttrs(await File.ReadAllTextAsync(snapshotFile));
            foreach (var (k, v) in snap)
            {
                if (ReadOnlyAttributes.Contains(k)) continue;
                attrs[k] = v;
            }
            Console.WriteLine($"Loaded snapshot: {snapshotFile}");
        }

        // 2) CLI --attribute overrides take precedence.
        foreach (var kv in GetAttributes(args))
        {
            attrs[kv.Key] = kv.Value;
        }

        // 3) Infer FIFO from the name.
        if (nameOrUrl.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase))
        {
            attrs["FifoQueue"] = "true";
        }

        Console.WriteLine($"Enabling (recreating) queue '{nameOrUrl}'...");
        var response = await client.CreateQueueAsync(new CreateQueueRequest
        {
            QueueName = nameOrUrl,
            Attributes = attrs.Count == 0 ? null : attrs
        });

        Console.WriteLine($"  {response.QueueUrl}");
        return 0;
    }

    // ---- Helpers --------------------------------------------------------

    private static async Task<string> ResolveQueueUrlAsync(AmazonSQSClient client, string nameOrUrl)
    {
        if (nameOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            nameOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return nameOrUrl;
        }

        // Treat as a name; look it up.
        var list = await client.ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = nameOrUrl });
        var match = (list.QueueUrls ?? new List<string>())
            .FirstOrDefault(u => string.Equals(u[(u.LastIndexOf('/') + 1)..], nameOrUrl, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new QueueDoesNotExistException($"Queue '{nameOrUrl}' does not exist.");
        }
        return match;
    }

    private static async Task<bool> QueueExistsAsync(AmazonSQSClient client, string nameOrUrl)
    {
        try
        {
            _ = await ResolveQueueUrlAsync(client, nameOrUrl);
            return true;
        }
        catch (QueueDoesNotExistException)
        {
            return false;
        }
    }

    private static async Task<Dictionary<string, string>> GetAttributesAsync(AmazonSQSClient client, string url)
    {
        var resp = await client.GetQueueAttributesAsync(new GetQueueAttributesRequest
        {
            QueueUrl = url,
            AttributeNames = new List<string> { "All" }
        });
        return new Dictionary<string, string>(resp.Attributes, StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<KeyValuePair<string, string>> GetAttributes(string[] args)
    {
        // Recognised: --attribute Key=Value   (repeatable)
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--attribute", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "-a", StringComparison.OrdinalIgnoreCase))
            {
                var parts = args[i + 1].Split('=', 2);
                if (parts.Length == 2)
                {
                    yield return new KeyValuePair<string, string>(parts[0], parts[1]);
                }
            }
        }
    }

    private static bool HasFlag(string[] args, string flag)
        => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetFlag(string[] args, string longName, string shortName)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], longName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], shortName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static string SafeFileName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            sb.Append(invalid.Contains(c) ? '_' : c);
        }
        return sb.ToString();
    }

    // Tiny JSON serializer — we keep the snapshot in a simple flat form.
    private static string SerializeAttrs(Dictionary<string, string> attrs)
    {
        var sb = new StringBuilder();
        sb.Append('{');
        bool first = true;
        foreach (var (k, v) in attrs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(k.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            sb.Append(':');
            sb.Append('"').Append(v.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
        }
        sb.Append('}');
        return sb.ToString();
    }

    private static Dictionary<string, string> DeserializeAttrs(string json)
    {
        // Quick-and-dirty flat JSON parser; values are strings only.
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        while (i < json.Length)
        {
            int keyStart = json.IndexOf('"', i);
            if (keyStart < 0) break;
            int keyEnd = json.IndexOf('"', keyStart + 1);
            string key = json.Substring(keyStart + 1, keyEnd - keyStart - 1);
            int colon = json.IndexOf(':', keyEnd);
            int valStart = json.IndexOf('"', colon);
            int valEnd = json.IndexOf('"', valStart + 1);
            string val = json.Substring(valStart + 1, valEnd - valStart - 1);
            result[key] = val;
            i = valEnd + 1;
        }
        return result;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("""
            AwsConsole — list and manage LocalStack SQS queues

            Usage:
              AwsConsole                                  List all queues
              AwsConsole list [prefix|--prefix P]        List queues (optionally filtered)
              AwsConsole browse                           Interactively pick a queue and
                                                         peek at its messages (non-destructive)
              AwsConsole create <name> [--fifo] [--attribute K=V ...]
                                                         Create a queue
              AwsConsole delete <name|url>                Delete a queue
              AwsConsole disable <name|url>               Delete a queue and save its
                                                         attributes to %TEMP% so it can
                                                         be recreated identically
              AwsConsole enable <name|url> [--attribute K=V ...]
                                                         Re-create a previously disabled
                                                         queue from the saved snapshot

            Aliases: ls=list, b=browse, rm=delete, off=disable, on=enable, new=create

            Examples:
              AwsConsole list
              AwsConsole list UserUpserted
              AwsConsole browse
              AwsConsole create MyQueue --fifo
              AwsConsole create MyQueue --attribute VisibilityTimeout=60 --attribute KmsMasterKeyId=alias/aws/sqs
              AwsConsole disable UserUpserted_PersonService.fifo
              AwsConsole enable  UserUpserted_PersonService.fifo
            """);
        return 0;
    }

    private static int Fail(string message)
    {
        Console.WriteLine($"Error: {message}");
        return 1;
    }
}