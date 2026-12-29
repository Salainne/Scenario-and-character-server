namespace ScenarioServer;

// A missing period index is either the character's default or an opening with no period.
public sealed record PeriodChance(int? Index, int Tickets, bool IsDefault = false);

internal static class RoutineLottery
{
    // Keep detail-only periods (e.g. clothing) as alternatives when no activity is eligible.
    internal static Period[] Candidates(IEnumerable<Period> periods)
    {
        var pool = periods.Where(p => p.Chance > 0).ToArray();
        return pool.Any(p => p.HasActivities) ? pool.Where(p => p.HasActivities).ToArray() : pool;
    }

    private static T? Pick<T>(T[] choices, Func<T, int> weight, Func<int, int> draw, int minimum)
        where T : class
    {
        if (choices.Length == 0) return null;
        var total = choices.Sum(weight);
        if (choices.Length == 1 && total >= minimum) return choices[0];
        var ticket = draw(Math.Max(minimum, total));
        foreach (var choice in choices)
        {
            ticket -= weight(choice);
            if (ticket < 0) return choice;
        }
        return null;
    }

    // Only the period draw can miss. The number of activities never changes its chance.
    internal static Period? DrawPeriod(Period[] candidates, Func<int, int> draw) =>
        Pick(candidates, p => p.Chance, draw, 100);

    internal static string? DrawActivity(Period period, Func<int, int> draw) =>
        period.Prompt ?? Pick(period.Prompts?.Where(a => a.Enabled).ToArray() ?? [],
            activity => activity.Weight, draw, 0)?.Text;

    internal static PeriodChance[] Preview(Character actor, Catalog catalog, DateOnly date, TimeOnly time)
    {
        var candidates = Candidates(actor.MatchingPeriods(catalog, date, time));
        var chances = candidates.Select(p => new PeriodChance(
            Array.FindIndex(actor.Periods, item => ReferenceEquals(item, p)), p.Chance)).ToList();
        var remaining = 100 - chances.Sum(p => p.Tickets);
        if (remaining > 0)
            chances.Add(new(null, remaining, actor.Default?.AppliesOn(catalog, date) == true));
        return chances.ToArray();
    }
}
