using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScenarioServer;

internal sealed partial class PromptVariables
{
    private readonly Dictionary<string, string> _values;

    public PromptVariables(Dictionary<string, JsonElement>? variables, DateOnly date, TimeOnly time, string zone,
        bool usePreviewClock = false)
    {
        string? Read(string key)
        {
            if (usePreviewClock && key.StartsWith("CURRENT_", StringComparison.Ordinal)) return null;
            if (variables is null || (!variables.TryGetValue("{{" + key + "}}", out var value)
                && !variables.TryGetValue(key, out value)))
                return null;
            if (key == "USER_AGE" && value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var age))
                return age.ToString(CultureInfo.InvariantCulture);
            if (value.ValueKind != JsonValueKind.String) return null;
            var text = value.GetString()?.Trim();
            return text is { Length: > 0 and <= 512 } && !text.Any(char.IsControl) ? text : null;
        }

        // Client time describes the user. It never changes scenario or routine selection.
        var stamp = Read("CURRENT_DATETIME");
        if (DateTime.TryParseExact(stamp, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var clientTime))
        {
            date = DateOnly.FromDateTime(clientTime);
            time = TimeOnly.FromDateTime(clientTime);
        }
        if (TryDate(Read("CURRENT_DATE"), out var clientDate)) date = clientDate;
        var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var timeText = Read("CURRENT_TIME") ?? time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var birth = Read("USER_BIRTH_DATE");
        _values = new(StringComparer.Ordinal)
        {
            ["CURRENT_WEEKDAY"] = Read("CURRENT_WEEKDAY") ?? date.DayOfWeek.ToString(),
            ["CURRENT_DATETIME"] = stamp ?? $"{dateText} {timeText}",
            ["CURRENT_DATE"] = dateText,
            ["CURRENT_TIME"] = timeText,
            ["CURRENT_TIMEZONE"] = Read("CURRENT_TIMEZONE") ?? zone,
            ["USER_NAME"] = Read("USER_NAME") ?? "Unknown",
            ["USER_GENDER"] = Read("USER_GENDER") ?? "Unknown",
            ["USER_BIRTH_DATE"] = birth ?? "Unknown",
            ["USER_AGE"] = Read("USER_AGE") ?? Age(birth, date),
            ["USER_LOCATION"] = Read("USER_LOCATION") ?? "Unknown"
        };
    }

    private static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static string Age(string? birth, DateOnly today)
    {
        if (!TryDate(birth, out var birthday) || birthday > today) return "Unknown";
        var years = today.Year - birthday.Year;
        if ((today.Month, today.Day).CompareTo((birthday.Month, birthday.Day)) < 0) years--;
        return years.ToString(CultureInfo.InvariantCulture);
    }

    // A single pass keeps replacement values literal, even when they contain another token or '$'.
    public string Expand(string template) =>
        Token().Replace(template, match => _values.GetValueOrDefault(match.Groups[1].Value, match.Value));

    [GeneratedRegex(@"\{\{([A-Z_]+)\}\}")]
    private static partial Regex Token();
}
