using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ScenarioServer;

if (args.Length > 0 && args[0] is "--split-catalog" or "--check-migrations" or "--migrate")
{
    if (args.Length != 2 || string.IsNullOrWhiteSpace(args[1]))
    {
        Console.Error.WriteLine($"Brug {args[0]} <sti til catalog.json>");
        Environment.ExitCode = 2;
        return;
    }
    try
    {
        var path = Path.GetFullPath(args[1]);
        if (args[0] == "--split-catalog") CatalogFiles.Split(path);
        else DataUpgrade.Run(path, args[0] == "--check-migrations", Console.WriteLine);
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException
        or UnauthorizedAccessException or ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
    {
        Console.Error.WriteLine($"Kataloget kunne ikke behandles. {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddConsole();
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
    builder.WebHost.UseUrls("http://127.0.0.1:5188");

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RequestLog>();
builder.Services.AddSingleton<CatalogStore>();
builder.Services.AddSingleton<ActiveScenarios>();
builder.Services.AddSingleton<ImageStore>();
builder.Services.AddSingleton<ScenarioGallery>();
builder.Services.AddSingleton<ComfyUi>();
builder.Services.AddSingleton<CharacterSheets>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CharacterSheets>());
builder.Services.AddHttpClient("ComfyUI", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(45);
        client.MaxResponseContentBufferSize = ScenarioGallery.MaxBytes;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    .RemoveAllLoggers();
builder.Services.AddDataProtection().SetApplicationName("Scenebook");
builder.Services.AddSingleton<OpenWebUiConnection>();
builder.Services.AddSingleton<ScenarioLauncher>();
builder.Services.AddSingleton<WritingAssistant>();
builder.Services.AddHttpClient("OpenWebUI", client => client.Timeout = TimeSpan.FromMinutes(3))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    .RemoveAllLoggers();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CatalogStore>());
builder.Services.AddHttpClient("OpenMeteo", client => client.Timeout = TimeSpan.FromSeconds(10))
    .RemoveAllLoggers();
builder.Services.AddSingleton<Weather>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Weather>());
builder.Services.AddHostedService<ScenarioArchiveService>();
builder.Services.AddSingleton<ScenarioContinuation>();
builder.Services.AddSingleton<AutomationService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AutomationService>());

var app = builder.Build();
var apiKey = app.Configuration["Scenario:ApiKey"];
app.Use(app.Services.GetRequiredService<RequestLog>().RecordAsync);
app.MapAdmin();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
async ValueTask<object?> AuthorizeApi(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
{
    var http = context.HttpContext;
    http.Response.Headers.CacheControl = "no-store";
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        if (http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))
            return Results.Unauthorized();
    }
    else if (!CryptographicOperations.FixedTimeEquals(
        Encoding.UTF8.GetBytes(apiKey), Encoding.UTF8.GetBytes(http.Request.Headers["X-Api-Key"].ToString())))
    {
        return Results.Unauthorized();
    }

    try
    {
        return await next(context);
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
    {
        app.Logger.LogError(ex, "Kunne ikke læse eller gemme chatten.");
        return Results.Problem("Det aktive scenarie kunne ikke indlæses eller gemmes.");
    }
}

app.MapPost("/api/prompt", (PromptRequest request, CatalogStore catalogs,
    TimeProvider clock, Weather weather, ActiveScenarios chats) =>
    Prompts.Resolve(request, catalogs.Current, clock.GetUtcNow(), weather.Current, chats))
    .AddEndpointFilter(RequestLog.CaptureFilterCall)
    .AddEndpointFilter(AuthorizeApi);

app.MapPost("/api/command", (ScenarioCommand request, ActiveScenarios chats) => chats.Command(request))
    .AddEndpointFilter(RequestLog.CaptureFilterCall)
    .AddEndpointFilter(AuthorizeApi);

app.MapGet("/api/character/{id}", (string id, string? scenario, string? chatId, string? localTime,
    DateOnly? localDate, CatalogStore catalogs, TimeProvider clock, Weather weather, ActiveScenarios chats) =>
    Prompts.Status(id, scenario, chatId, localTime, localDate, catalogs.Current, clock.GetUtcNow(), weather.Current, chats))
    .AddEndpointFilter(AuthorizeApi);

app.Run();

public partial class Program;
