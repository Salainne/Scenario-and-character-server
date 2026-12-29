namespace ScenarioServer;

internal static class Week
{
    private static readonly string[] Names = Enum.GetNames<DayOfWeek>()
        .Select(name => name.ToLowerInvariant()).ToArray();

    internal static void Validate(string[]? days)
    {
        if (days is not null && (days.Length == 0 || days.Distinct().Count() != days.Length ||
            days.Any(day => !Names.Contains(day))))
            throw new InvalidDataException("Vælg mindst én gyldig ugedag og kun én af hver.");
    }

    // A Friday window from 18:00 to 02:00 is still Friday's window at 01:00 Saturday.
    internal static bool Includes(string[]? days, DateOnly date, bool overnight = false) =>
        days is null || days.Contains(Names[((int)date.DayOfWeek + (overnight ? 6 : 0)) % 7]);
}
