namespace ScenarioServer;

// Two consecutive durations, copied from the catalog when a story starts.
public sealed record ScenarioTimeouts(int InactiveAfterMinutes = 300, int ArchiveAfterInactiveMinutes = 300)
{
    internal static readonly ScenarioTimeouts Default = new();
    internal const int MaxMinutes = 365 * 24 * 60;

    internal void Validate()
    {
        if (InactiveAfterMinutes is < 1 or > MaxMinutes || ArchiveAfterInactiveMinutes is < 1 or > MaxMinutes)
            throw new InvalidDataException("Vælg mellem 1 minut og 365 dage for hver scenariefrist.");
    }
}
