using AwsSqs.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AwsSqs.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();

        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-SemiBold.ttf", "OpenSansSemiBold");
            });

        builder.Services.AddMauiBlazorWebView();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        // ── Config ───────────────────────────────────────────────────────
        // Pick which appsettings file to layer on top of the base one.
        // Defaults to "Development" (LocalStack). Set APP_ENVIRONMENT=Production
        // before launching to point at real AWS instead.
        var env = Environment.GetEnvironmentVariable("APP_ENVIRONMENT") ?? "Development";

        builder.Configuration
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{env}.json", optional: true);

        builder.Services.Configure<SqsSettings>(
            builder.Configuration.GetSection("SqsSettings"));
        // ─────────────────────────────────────────────────────────────────

        builder.Services.AddSingleton<ISqsService, SqsService>();

        return builder.Build();
    }
}