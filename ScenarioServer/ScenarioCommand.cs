namespace ScenarioServer;

// This endpoint deals only with an existing chat. It must never draw a scene or consume a prompt delivery.
internal sealed record ScenarioCommand(string ChatId, string Model, string Command, int? Minutes = null,
    string? TurnId = null)
{
    internal const int MaxPauseMinutes = 365 * 24 * 60;

    internal bool Valid =>
        !string.IsNullOrWhiteSpace(ChatId) && ChatId.Length <= 200 && !ChatId.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(Model) && Model.Length <= 512 && !Model.Any(char.IsControl) &&
        TurnId is not { Length: > 200 } &&
        (Command == "/pause" ? Minutes is >= 1 and <= MaxPauseMinutes :
            Minutes is null && Command is "/status" or "/startautomation" or "/stopautomation" or "/endscenario");

    // Open WebUI stores the command as a user turn, even though its reply only contains a status.
    internal static bool IsCommand(string text)
    {
        if (!text.StartsWith('/')) return false;
        return text.ToLowerInvariant() is "/status" or "/help" or "/startautomation" or "/stopautomation" or "/endscenario" or "/pause"
            || (text.StartsWith("/pause", StringComparison.OrdinalIgnoreCase) && text.Length > 6 &&
                text[6] is ' ' or '\t' && !text.Contains('\n') && !text.Contains('\r'));
    }

    internal static string Automation(ActiveScenario chat, Catalog catalog, DateTimeOffset now)
    {
        if (!chat.AutoUpdate) return "Automatisk opfølgning er slået fra.";
        if (chat.AutomationPausedUntil is { } until && until > now)
            return $"Automatisk opfølgning er sat på pause til {TimeZoneInfo.ConvertTime(until, catalog.Zone):dd.MM.yyyy HH:mm}.";
        if (chat.ScenarioId is { } id && catalog.Scenarios.GetValueOrDefault(id) is not { Enabled: true, AutoUpdate: true })
            return "Opfølgning er slået til i chatten, men blokeret af scenarieskabelonen.";
        if (catalog.Automation is not { Enabled: true, Chance: > 0 } settings)
            return "Opfølgning er slået til i chatten, men automatikken er slået fra eller sat til 0 % i Indstillinger.";
        if (!Guid.TryParseExact(chat.ChatId, "D", out _))
            return "Opfølgning er slået til, men chat-id’et er ikke et Open WebUI-id.";
        return $"Automatisk opfølgning er slået til. Næste ventetid er mindst {settings.NextWait(chat)} min.";
    }

    internal static string Status(ActiveScenario chat, Catalog catalog, DateTimeOffset now)
    {
        var name = catalog.Characters[chat.Character].Name ?? chat.Character;
        var parts = new List<string> { name, chat.Title };
        if (chat.ActiveHairstyles.TryGetValue(chat.Character, out var hair)) parts.Add(hair.Name);
        if (chat.ActiveClothing is { } clothing)
        {
            if (!clothing.Modified && !string.IsNullOrWhiteSpace(clothing.OutfitName))
                parts.Add(clothing.OutfitName);
            var layers = Character.Slots.SelectMany(clothing.Slots.Get).Select(layer => layer.Name);
            var worn = string.Join(", ", layers);
            if (worn.Length > 0) parts.Add(worn);
        }
        parts.Add(Automation(chat, catalog, now));
        return string.Join(" · ", parts);
    }
}
