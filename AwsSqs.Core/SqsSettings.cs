namespace AwsSqs.Core;

public sealed class SqsSettings
{
    public string EndpointUrl { get; set; } = "http://localhost:4566";
    public string Region { get; set; } = "us-east-2";
    public string AccessKey { get; set; } = "test";
    public string SecretKey { get; set; } = "test";
}