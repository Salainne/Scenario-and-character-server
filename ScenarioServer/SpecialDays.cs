namespace ScenarioServer;

public sealed record SpecialDay(string Name, DateOnly? Date = null, bool Annual = true,
    string? Text = null, bool Enabled = true, int? EasterOffset = null, bool Holiday = false)
{
    internal static readonly IReadOnlyDictionary<string, SpecialDay> Defaults = new Dictionary<string, SpecialDay>
    {
        ["nytaarsdag"] = new("Nytårsdag", new(2000, 1, 1), Holiday: true),
        ["skaertorsdag"] = new("Skærtorsdag", EasterOffset: -3, Holiday: true),
        ["langfredag"] = new("Langfredag", EasterOffset: -2, Holiday: true),
        ["paaskedag"] = new("Påskedag", EasterOffset: 0, Holiday: true),
        ["anden-paaskedag"] = new("2. påskedag", EasterOffset: 1, Holiday: true),
        ["kristi-himmelfart"] = new("Kristi himmelfartsdag", EasterOffset: 39, Holiday: true),
        ["pinsedag"] = new("Pinsedag", EasterOffset: 49, Holiday: true),
        ["anden-pinsedag"] = new("2. pinsedag", EasterOffset: 50, Holiday: true),
        ["grundlovsdag"] = new("Grundlovsdag", new(2000, 6, 5)),
        ["juleaften"] = new("Juleaften", new(2000, 12, 24)),
        ["juledag"] = new("Juledag", new(2000, 12, 25), Holiday: true),
        ["anden-juledag"] = new("2. juledag", new(2000, 12, 26), Holiday: true),
        ["nytaarsaften"] = new("Nytårsaften", new(2000, 12, 31))
    };

    internal static void Validate(string id, SpecialDay? day)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Trim() != id || string.IsNullOrWhiteSpace(day?.Name) ||
            day.Name.Length > 120 || day.Text?.Length > 2000 ||
            (day.Date is null) == (day.EasterOffset is null) ||
            day.EasterOffset is < -60 or > 60 || day.EasterOffset is not null && !day.Annual)
            throw new InvalidDataException($"Kontrollér navn, tekst og dato for mærkedagen '{id}'.");
    }

    internal DateOnly? InYear(int year)
    {
        if (EasterOffset is int offset) return Easter(year).AddDays(offset);
        if (Date is not { } date || !Annual) return Date?.Year == year ? Date : null;
        // A 29 February birthday only occurs in leap years.
        return date.Day > DateTime.DaysInMonth(year, date.Month) ? null : new(year, date.Month, date.Day);
    }

    // Gregorian computus (Meeus/Jones/Butcher). All movable holidays use Easter Sunday as day zero.
    private static DateOnly Easter(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = (19 * a + b - b / 4 - g + 15) % 30;
        var l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var n = h + l - 7 * m + 114;
        return new(year, n / 31, n % 31 + 1);
    }
}

// No rule = off. A rule either supplies optional background or gates a new opening.
public sealed record SpecialDayRule(bool Only = false, string[]? Ids = null)
{
    internal void Validate(Catalog catalog)
    {
        if (Ids is not null && (Ids.Length == 0 || Ids.Distinct().Count() != Ids.Length ||
            Ids.Any(id => id is null || !catalog.Calendar.ContainsKey(id))))
            throw new InvalidDataException("En valgt mærkedag findes ikke, er gentaget eller er stadig i brug.");
    }

    private IEnumerable<SpecialDay> On(Catalog catalog, DateOnly date) =>
        catalog.Calendar.Where(pair => pair.Value.Enabled && (Ids is null || Ids.Contains(pair.Key)) &&
                pair.Value.InYear(date.Year) == date)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value);

    internal bool Allows(Catalog catalog, DateOnly date) => !Only || On(catalog, date).Any();

    // Freeze special openings when they start. A later turn must not retell the story with a new occasion.
    internal string Opening(Catalog catalog, DateOnly date, string prompt)
    {
        var days = On(catalog, date).ToArray();
        var names = string.Join(", ", days.Select(d => d.Name));
        var notes = string.Join("\n", days.Where(d => !string.IsNullOrWhiteSpace(d.Text))
            .Select(d => days.Length == 1 ? d.Text : $"{d.Name} – {d.Text}"));
        var hasName = prompt.Contains("[mærkedagsnavn]") || prompt.Contains("{{SPECIAL_DAY_NAME}}");
        var hasText = prompt.Contains("[mærkedagstekst]") || prompt.Contains("{{SPECIAL_DAY_TEXT}}");
        prompt = prompt.Replace("[mærkedagsnavn]", names).Replace("{{SPECIAL_DAY_NAME}}", names)
            .Replace("[mærkedagstekst]", notes).Replace("{{SPECIAL_DAY_TEXT}}", notes);
        var details = new List<string>();
        if (!hasName) details.Add(names);
        if (!hasText && notes.Length > 0) details.Add(notes);
        return details.Count == 0 ? prompt : $"[Dagens mærkedag]\n{string.Join('\n', details)}\n{prompt}";
    }

    internal string? Background(Catalog catalog, DateOnly today)
    {
        if (Only) return null;
        string[] labels = ["For 3 dage siden", "For 2 dage siden", "I går", "I dag", "I morgen", "Om 2 dage", "Om 3 dage"];
        var lines = new List<string>();
        for (var delta = -3; delta <= 3; delta++)
        {
            if (today.DayNumber + delta < 0 || today.DayNumber + delta > DateOnly.MaxValue.DayNumber) continue;
            var date = today.AddDays(delta);
            foreach (var day in On(catalog, date))
            {
                var note = string.IsNullOrWhiteSpace(day.Text) ? "" : $" – {day.Text}";
                lines.Add($"{labels[delta + 3]} ({date:dd-MM-yyyy}) – {day.Name}{note}");
            }
        }
        return lines.Count == 0 ? null : "[Mærkedage – valgfri baggrund, brug kun hvis det passer i samtalen]\n" +
            string.Join('\n', lines);
    }
}
