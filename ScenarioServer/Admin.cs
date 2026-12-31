using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScenarioServer;

internal static class Admin
{
    internal sealed record Preview(JsonElement Catalog, PromptRequest? Request);

    internal static void MapAdmin(this WebApplication app)
    {
        var key = app.Configuration["Scenario:AdminKey"];
        app.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/admin"))
            {
                http.Response.Headers.ContentSecurityPolicy =
                    "default-src 'self'; img-src 'self' blob:; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
                http.Response.Headers.CacheControl = "no-cache";
            }
            if (http.Request.Path.StartsWithSegments("/api/admin"))
            {
                http.Response.Headers.CacheControl = "no-store";
                var local = http.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) &&
                    http.Request.Host.Host is "127.0.0.1" or "localhost" or "[::1]";
                var authorized = string.IsNullOrWhiteSpace(key) ? local :
                    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key),
                        Encoding.UTF8.GetBytes(http.Request.Headers["X-Admin-Key"].ToString()));

                if (!authorized || http.Request.Headers["X-Scenario-Admin"] != "1" ||
                    http.Request.Headers["Sec-Fetch-Site"] == "cross-site")
                {
                    http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
            }
            await next();
        });

        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/", () => Results.Redirect("/admin/"));

        var api = app.MapGroup("/api/admin");
        api.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException
                or TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                return Results.BadRequest(ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.Problem("Filen kunne ikke læses eller skrives. Kontrollér filadgangen.");
            }
        });

        api.MapGet("/debug", (RequestLog log, Guid? version) => log.Read(version));
        api.MapPost("/debug/clear", (RequestLog log) =>
        {
            log.Clear();
            return Results.NoContent();
        });

        api.MapPost("/images", (ImageStore images, HttpRequest request, CancellationToken token) =>
            images.Upload(request, token));
        api.MapGet("/images/{id}", (ImageStore images, string id, HttpResponse response) => images.Get(id, response));
        var gallery = api.MapGroup("/gallery/{scene}");
        gallery.MapGet("/", (string scene, ScenarioGallery store) => store.List(scene));
        gallery.MapPost("/", (string scene, HttpRequest request, ScenarioGallery store, CancellationToken token) =>
            store.Add(scene, request, token));
        gallery.MapGet("/{id}", (string scene, string id, HttpResponse response, ScenarioGallery store) =>
            store.Image(scene, id, response));
        gallery.MapDelete("/{id}", (string scene, string id, ScenarioGallery store) => store.Remove(scene, id));

        var sheets = api.MapGroup("/character-sheet");
        sheets.MapGet("/", (string character, string? chatId, CharacterSheets service) => service.View(character, chatId));
        sheets.MapPost("/render", (CharacterSheets.Request request, CharacterSheets service) => service.Start(request));
        sheets.MapGet("/products", (string character, string kind, CharacterSheets service) =>
            service.Products(character, kind));
        sheets.MapPost("/products/render", (CharacterSheets.ProductRequest request, CharacterSheets service) =>
            service.Products(request.Character, request.Kind, request));
        sheets.MapGet("/jobs/{id:guid}", (Guid id, CharacterSheets service) => service.Progress(id));
        sheets.MapGet("/images/{look}", (string look, CharacterSheets service, HttpResponse response) =>
            service.Image(look, response));

        var comfy = api.MapGroup("/comfyui");
        comfy.MapGet("/", (ComfyUi service) => service.Status());
        comfy.MapPut("/", (ComfyUi service, ComfyUi.Settings settings) => service.Save(settings));
        comfy.MapDelete("/", (ComfyUi service) => service.Clear());
        comfy.MapPost("/inspect", (ComfyUi.Upload upload) => new ComfyWorkflow(upload.Workflow).Fields);
        comfy.MapPost("/jobs", (ComfyUi service, ComfyUi.Request request, CancellationToken token) =>
            service.Start(request, token));
        comfy.MapGet("/jobs/{id:guid}", (Guid id, ComfyUi service, CancellationToken token) =>
            service.Result(id, token));

        var webui = api.MapGroup("/open-webui");
        webui.MapGet("/", (OpenWebUiConnection connection) => connection.Status());
        webui.MapPut("/", (OpenWebUiConnection connection, OpenWebUiConnection.Settings settings) => connection.Save(settings));
        webui.MapDelete("/", (OpenWebUiConnection connection) => connection.Clear());
        webui.MapGet("/models", (WritingAssistant writer, CancellationToken token) => writer.ModelsAsync(token));
        webui.MapPost("/write", (WritingAssistant writer, WritingAssistant.Draft draft, CancellationToken token) =>
            writer.WriteAsync(draft, token));
        webui.MapPost("/model-tools", (OpenWebUiConnection connection, OpenWebUiConnection.ToolPreview preview, CancellationToken token) =>
            connection.PreviewToolsAsync(preview, token));
        webui.MapPost("/options", (ScenarioLauncher service, ScenarioLauncher.Selection selection, CancellationToken token) =>
            service.OptionsAsync(selection, token));
        webui.MapPost("/start", (ScenarioLauncher service, ScenarioLauncher.Selection selection, CancellationToken token) =>
            service.StartAsync(selection, token)).AddEndpointFilter(RequestLog.CaptureStart);

        api.MapGet("/automation", (AutomationService service) => service.Status);
        api.MapGet("/weather", (Weather weather) => new { weather.Status, weather.Current, weather.HasServerLocation });
        api.MapGet("/active", (ActiveScenarios chats, bool? grouped) =>
            grouped == true ? chats.Overview() : Results.Ok(chats.List()));
        api.MapPost("/active/{id}", (string id, ActiveScenarios.Edit edit, ActiveScenarios chats) =>
            chats.Update(id, edit, archive: false));
        api.MapPost("/active/{id}/archive", (string id, ActiveScenarios.Edit edit, ActiveScenarios chats) =>
            chats.Update(id, edit, archive: true));
        api.MapGet("/archive", (ActiveScenarios chats) => chats.ListArchive());
        api.MapGet("/archive/{id}", (string id, ActiveScenarios chats) => chats.ViewArchive(id));
        api.MapPost("/archive/{id}/restore", (string id, ActiveScenarios chats) => chats.Restore(id));
        api.MapDelete("/archive/{id}", (string id, ActiveScenarios chats) => chats.DeleteArchived(id));

        api.MapGet("/calendar", (CatalogStore store, int year) =>
        {
            if (year is < 1 or > 9999) return Results.BadRequest("Ugyldigt kalenderår.");
            var days = store.Current.Calendar;
            return Results.Ok(new { entries = days, dates = days.ToDictionary(p => p.Key, p => p.Value.InYear(year)) });
        });

        api.MapGet("/catalog", (HttpResponse response, CatalogStore store) =>
        {
            var snapshot = store.Snapshot();
            response.Headers.ETag = snapshot.ETag;
            return Results.Text(snapshot.Json, "application/json");
        });

        api.MapPut("/catalog", (HttpContext http, CatalogStore store, JsonElement catalog) =>
        {
            var version = store.Save(catalog.GetRawText(), http.Request.Headers.IfMatch.ToString());
            if (version is null)
                return Results.Conflict("Kataloget er ændret på disken. Kopiér dine ændringer, og genindlæs siden.");
            http.Response.Headers.ETag = version;
            return Results.NoContent();
        });

        api.MapPost("/preview", (Preview preview, TimeProvider clock, Weather weather) =>
        {
            if (preview.Catalog.ValueKind != JsonValueKind.Object || preview.Request is null)
                return Results.BadRequest("Angiv katalog og prøvevalg.");
            return Prompts.Resolve(preview.Request, Catalog.Parse(preview.Catalog.GetRawText()),
                clock.GetUtcNow(), weather.Current, preview: true);
        });
    }
}
