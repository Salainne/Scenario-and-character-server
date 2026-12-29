namespace ScenarioServer;

public sealed record AutomationSettings(bool Enabled = false, int IntervalMinutes = 5, int Chance = 33,
    int WaitMinutes = 15, string? PlannerModel = null)
{
    internal const int FinalWait = 180;

    // Always use the configured first wait, then only milestones longer than the previous one.
    internal int NextWait(ActiveScenario chat) => Math.Max(WaitMinutes, chat.LastFollowUpWaitMinutes switch
    {
        0 => 0,
        < 15 => 15,
        < 30 => 30,
        < 60 => 60,
        _ => FinalWait
    });

    internal void Validate()
    {
        if (IntervalMinutes is < 1 or > 1440 || WaitMinutes is < 1 or > FinalWait || Chance is < 0 or > 100 ||
            PlannerModel?.Length > 256 || PlannerModel?.Any(char.IsControl) == true)
            throw new InvalidDataException("Kontrollér interval, ventetid, sandsynlighed og model for automatikken.");
    }
}

internal sealed class AutomationService(CatalogStore catalogs, ActiveScenarios chats, ScenarioContinuation continuation,
    ScenarioLauncher launcher, OpenWebUiConnection connection, TimeProvider clock, ILogger<AutomationService> logger)
    : BackgroundService
{
    internal sealed record Round(DateTimeOffset? LastAt = null, string? Result = null,
        int? HttpStatus = null, DateTimeOffset? NextAt = null, bool Running = false);

    private volatile Round _status = new();
    internal Round Status => _status;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Poll local settings only. Neither a restart nor a missed timer tick should send a burst.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        int? interval = null;
        do
        {
            var options = catalogs.Current.Automation;
            var minutes = options?.Enabled == true ? options.IntervalMinutes : (int?)null;
            var now = clock.GetUtcNow();
            if (interval != minutes)
            {
                interval = minutes;
                _status = _status with { NextAt = interval.HasValue ? now.AddMinutes(interval.Value) : null };
            }
            if (_status.NextAt is not { } next || next > now) continue;
            _status = _status with { Running = true, NextAt = null };
            Round round;
            try
            {
                round = await RunOnceAsync(Random.Shared.Next, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Never log prompts, message text, credentials or arbitrary upstream errors.
                logger.LogWarning("Automatik afbrudt ({ErrorType}).", ex.GetType().Name);
                round = new(Result: "failed", HttpStatus: (int?)(ex as HttpRequestException)?.StatusCode);
            }
            var finished = clock.GetUtcNow();
            _status = round with { LastAt = finished, NextAt = finished.AddMinutes(options!.IntervalMinutes) };
            logger.LogInformation("Scenarieautomatik: {Result} {HttpStatus}", round.Result, round.HttpStatus);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static bool Participates(Catalog catalog, ActiveScenario item) =>
        item.AutoUpdate && item.ArchivedAt is null && Guid.TryParseExact(item.ChatId, "D", out _) &&
        catalog.Models.GetValueOrDefault(item.Model)?.Character == item.Character &&
        (item.ScenarioId is null || catalog.Scenarios.GetValueOrDefault(item.ScenarioId) is { Enabled: true, AutoUpdate: true });

    internal async Task<Round> RunOnceAsync(Func<int, int> draw, CancellationToken token)
    {
        var catalog = catalogs.Current;
        if (catalog.Automation is not { Enabled: true } options) return new(Result: "off");
        if (draw(100) >= options.Chance) return new(Result: "skipped");
        if (connection.Read() is not { } settings) return new(Result: "connection");

        var now = clock.GetUtcNow();
        var open = chats.List();
        var participants = open.Where(item => Participates(catalog, item)).ToArray();
        if (participants.Length > 0)
        {
            // A cooling-down or busy conversation is not a reason to create a new chat.
            var ready = participants.Where(item => !(item.AutomationPausedUntil > now) &&
                !(item.AutoArchiveAt <= now) &&
                item.LastActivityAt <= now.AddMinutes(-options.NextWait(item))).ToArray();
            if (ready.Length == 0) return new(Result: "waiting");
            var item = ready[draw(ready.Length)];
            return new(Result: await continuation.ContinueAsync(catalog, item, settings, now, token));
        }

        var local = TimeZoneInfo.ConvertTime(now, catalog.Zone).DateTime;
        var selection = ChooseStart(catalog, open, local, draw);
        if (selection is null) return new(Result: "none");
        var result = await launcher.StartAsync(selection, token, catalog);
        return result is IValueHttpResult { Value: ScenarioLauncher.Outcome outcome }
            ? new(Result: outcome.State, HttpStatus: outcome.Status) : new(Result: "changed");
    }

    private static IEnumerable<KeyValuePair<string, ModelBinding>> StartModels(Catalog catalog, string character,
        ActiveScenario[] open, DateOnly date, TimeOnly time)
    {
        var actor = catalog.Characters[character];
        if (!actor.AutoStart || actor.StartPeriods(catalog, date, time).Length == 0 ||
            open.Any(chat => chat.Character == character && chat.StartedAutomatically && !chat.FollowUpsStopped)) return [];
        return catalog.Models.Where(pair => pair.Value.Character == character &&
            (string.IsNullOrEmpty(actor.AutoStartModel) || actor.AutoStartModel == pair.Key) &&
            (pair.Value.Scenario is not { } fixedId ||
                catalog.Scenarios[fixedId] is { AutoUpdate: true, Chance: > 0 } scene && scene.CanStart(catalog, character, date, time)));
    }

    internal static ScenarioLauncher.Selection? ChooseStart(Catalog catalog, ActiveScenario[] open,
        DateTime local, Func<int, int> draw)
    {
        var date = DateOnly.FromDateTime(local);
        var time = TimeOnly.FromDateTime(local);
        var actors = catalog.Characters.Keys.Select(id => StartModels(catalog, id, open, date, time).ToArray())
            .Where(models => models.Length > 0).ToArray();
        if (actors.Length == 0) return null;
        // First draw a character, so additional aliases do not increase its chances.
        var candidates = actors[draw(actors.Length)];
        var unbound = candidates.Where(pair => pair.Value.Scenario is null).ToArray();
        if (unbound.Length > 0) candidates = unbound;
        var actor = candidates[0].Value.Character;
        var choices = Prompts.StartChances(catalog, actor, date, time, autoStart: true);
        var scene = Prompts.DrawScenario(choices, draw);
        // Draw the scene before the alias. Multiple aliases must not multiply a template's chance.
        if (unbound.Length == 0)
            candidates = candidates.Where(pair => pair.Value.Scenario == scene).ToArray();
        if (candidates.Length == 0) return null;
        Period? period = null;
        if (scene is null)
        {
            // A miss consumes this round. Never open an empty chat or try the default a second time.
            period = RoutineLottery.DrawPeriod(catalog.Characters[actor].StartPeriods(catalog, date, time), draw);
            if (period is null) return null;
        }
        return new(scene, scene is null, actor, candidates[draw(candidates.Length)].Key) { SelectedPeriod = period };
    }

    // Recheck schedule and permissions after remote model and folder lookups.
    internal static bool CanStart(Catalog catalog, ScenarioLauncher.Selection selection, DateTime local, ActiveScenario[] open)
    {
        var date = DateOnly.FromDateTime(local);
        var time = TimeOnly.FromDateTime(local);
        return catalog.Automation?.Enabled == true && selection.Character is { } character &&
            !open.Any(chat => Participates(catalog, chat)) &&
            (!selection.RoutineOnly || catalog.Characters[character].StartPeriods(catalog, date, time)
                .Any(period => ReferenceEquals(period, selection.SelectedPeriod))) &&
            StartModels(catalog, character, open, date, time).Any(pair => pair.Key == selection.Model &&
                (pair.Value.Scenario is null || pair.Value.Scenario == selection.Scenario)) &&
            Prompts.StartChances(catalog, character, date, time, autoStart: true)
                .Any(choice => choice.Scenario == selection.Scenario);
    }
}
