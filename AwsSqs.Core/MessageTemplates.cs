using AwsSqs.Core.Models;

namespace AwsSqs.Core;

/// <summary>Built-in message templates. Extend this list as your event catalog grows.</summary>
public static class MessageTemplates
{
    public static readonly IReadOnlyList<MessageTemplate> All =
    [
        new MessageTemplate
        {
            Name = "UserUpserted",
            QueueNameHint = "UserUpserted",
            BodyJson = """
            {
              "eventId": "{{guid}}",
              "eventType": "UserUpserted",
              "occurredAt": "{{now}}",
              "userId": "{{guid}}",
              "email": "test.user@example.com",
              "firstName": "Test",
              "lastName": "User"
            }
            """
        },

        new MessageTemplate
        {
            Name = "PersonUpserted",
            QueueNameHint = "PersonUpserted",
            BodyJson = """
            {
              "eventId": "{{guid}}",
              "eventType": "PersonUpserted",
              "occurredAt": "{{now}}",
              "personId": "{{guid}}",
              "name": "Test Person",
              "dateOfBirth": "1990-01-01"
            }
            """
        },

        new MessageTemplate
        {
            Name = "ProviderUpserted",
            QueueNameHint = "ProviderUpserted",
            BodyJson = """
            {
              "eventId": "{{guid}}",
              "eventType": "ProviderUpserted",
              "occurredAt": "{{now}}",
              "providerId": "{{guid}}",
              "npi": "1234567890",
              "displayName": "Test Provider"
            }
            """
        },

        new MessageTemplate
        {
            Name = "Empty JSON",
            BodyJson = "{}"
        },

        new MessageTemplate
        {
            Name = "Blank",
            BodyJson = ""
        }
    ];

    /// <summary>Best-effort match: finds a template whose hint appears in the queue name.</summary>
    public static MessageTemplate? SuggestFor(string queueName) =>
        All.FirstOrDefault(t =>
            t.QueueNameHint is not null &&
            queueName.Contains(t.QueueNameHint, StringComparison.OrdinalIgnoreCase));
}