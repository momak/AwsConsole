using AwsSqs.App.Shared;
using AwsSqs.Core;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Routes>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });

// ── SQS ──────────────────────────────────────────────────────────────────
builder.Services.Configure<SqsSettings>(s =>
{
    s.EndpointUrl = "http://localhost:4566";
    s.Region = "us-east-2";
    s.AccessKey = "test";
    s.SecretKey = "test";
});
builder.Services.AddSingleton<ISqsService, SqsService>();
// ─────────────────────────────────────────────────────────────────────────

await builder.Build().RunAsync();