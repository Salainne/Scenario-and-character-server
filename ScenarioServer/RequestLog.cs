using System.Diagnostics;

namespace ScenarioServer;

// Keep only diagnostic metadata. Never buffer request/response bodies or copy headers.
internal sealed class RequestLog(TimeProvider clock)
{
    internal const int Capacity = 200;
    internal sealed record PromptInfo(string? Model, string? ChatId, string? Character, string? Scenario, string? Error,
        string? ChatSource = null, string? FilterVersion = null, string? SceneUpdate = null,
        string? LaunchState = null, int? WebUiStatus = null);
    internal sealed record Call(DateTimeOffset At, string Method, string Path, int Status, double DurationMs, PromptInfo? Prompt);

    private readonly Lock _gate = new();
    private readonly Queue<Call> _calls = new(Capacity);
    private Guid _version = Guid.NewGuid();

    private static string? Limit(string? value) => value is { Length: > 512 } ? value[..512] + "…" : value;

    // Prompt and command endpoints only. Their 4xx strings are fixed validation messages.
    internal static async ValueTask<object?> CaptureFilterCall(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var (model, chatId, sceneMode) = context.Arguments[0] switch
        {
            PromptRequest prompt => (prompt.Model, prompt.ChatId, prompt.SceneMode),
            ScenarioCommand command => (command.Model, command.ChatId, null),
            _ => throw new InvalidOperationException("Expected a filter request.")
        };
        var result = await next(context);
        var value = (result as IValueHttpResult)?.Value;
        var response = value as PromptResponse;
        var error = result is IStatusCodeHttpResult { StatusCode: >= 400 and < 500 } ? value as string : null;
        // Only store the filter's known diagnostic codes, never arbitrary header text.
        var headers = context.HttpContext.Request.Headers;
        var source = headers["X-Scenario-Chat-Source"].ToString();
        if (source is not ("direct" or "metadata" or "request" or "body-metadata" or "body" or
            "temporary" or "channel" or "folder" or "invalid" or "missing"))
            source = null;
        var version = Version.TryParse(headers["X-Scenario-Filter-Version"].ToString(), out var parsed)
            ? parsed.ToString() : null;
        context.HttpContext.Features.Set(new PromptInfo(Limit(model), Limit(chatId),
            Limit(response?.Character), Limit(response?.Scenario), Limit(error), source, version,
            sceneMode is null ? null : response?.SceneUpdate));
        return result;
    }

    internal static async ValueTask<object?> CaptureStart(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        if (result is IValueHttpResult { Value: ScenarioLauncher.Outcome outcome })
        {
            var selection = context.Arguments.OfType<ScenarioLauncher.Selection>().Single();
            context.HttpContext.Features.Set(new PromptInfo(Limit(outcome.Model), Limit(outcome.ChatId),
                Limit(selection.Character), Limit(selection.Scenario), null,
                LaunchState: outcome.State, WebUiStatus: outcome.Status));
        }
        return result;
    }

    internal async Task RecordAsync(HttpContext http, RequestDelegate next)
    {
        var path = http.Request.Path;
        if (path.StartsWithSegments("/api/admin/debug"))
        {
            await next(http);
            return;
        }

        var at = clock.GetUtcNow();
        var start = Stopwatch.GetTimestamp();
        int? failure = null;
        try
        {
            await next(http);
        }
        catch (Exception ex)
        {
            failure = ex is BadHttpRequestException bad ? bad.StatusCode : 500;
            throw;
        }
        finally
        {
            // Use route templates for parameterised paths instead of storing individual file or chat keys.
            var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern;
            var target = route?.Parameters.Count > 0 ? route.RawText : path.Value;
            var call = new Call(at, Limit(http.Request.Method)!, Limit(target) ?? "/",
                failure ?? http.Response.StatusCode, Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
                http.Features.Get<PromptInfo>());
            lock (_gate)
            {
                if (_calls.Count >= Capacity)
                    _calls.Dequeue();
                _calls.Enqueue(call);
                _version = Guid.NewGuid();
            }
        }
    }

    internal IResult Read(Guid? version)
    {
        lock (_gate)
        {
            if (version == _version)
                return Results.NoContent();
            return Results.Ok(new { version = _version, capacity = Capacity, calls = _calls.Reverse().ToArray() });
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _calls.Clear();
            _version = Guid.NewGuid();
        }
    }
}
