namespace AwsSqs.Core.Models;

/// <summary>A named, reusable message body preset (e.g. "UserUpserted") with placeholder support.</summary>
public sealed class MessageTemplate
{
    public required string Name { get; init; }
    public required string BodyJson { get; init; }
    public string? QueueNameHint { get; init; } // optional: suggests which queue this fits

    /// <summary>
    /// Renders the template, substituting placeholders:
    /// {{guid}}      → new GUID
    /// {{now}}       → current UTC timestamp, ISO 8601
    /// {{now_unix}}  → current UTC timestamp, Unix ms
    /// </summary>
    public string Render()
    {
        var now = DateTimeOffset.UtcNow;

        return BodyJson
            .Replace("{{guid}}", Guid.NewGuid().ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{{now}}", now.ToString("O"), StringComparison.OrdinalIgnoreCase)
            .Replace("{{now_unix}}", now.ToUnixTimeMilliseconds().ToString(), StringComparison.OrdinalIgnoreCase);
    }
}