namespace TechAvail.Core;

// Windows lent, given, placed and covered per cell (a key from the caller's key function, and a day).
// Lent: the starts of the windows the key's cell received. Given: windows its techs gave away. Placed: unplaced work
// put on the lent windows. Covered: some tech from another key that lists this one still has a window free.
public sealed record Lending(
    IReadOnlyDictionary<(string Key, DateOnly Date), List<DateTime>> Lent,
    IReadOnlyDictionary<(string Key, DateOnly Date), int> Given,
    IReadOnlyDictionary<(string Key, DateOnly Date), int> Placed,
    IReadOnlySet<(string Key, DateOnly Date)> Covered
);

// Rules: docs/business-rules.md#secondary-regions
public static class SecondaryLending
{
    sealed record Candidate(OpenWindows Windows, string Home, List<string> Wants);

    // techs hold their windows left after placing unassigned work, and lose the windows they lend. primary is a cell
    // before lending; unplaced holds each cell's work that found no window, in placement order. Only keys in cells are
    // lent to: a window lent to a key with no cell would leave its home and show nowhere.
    public static Lending Lend(
        IEnumerable<OpenWindows> techs,
        IReadOnlySet<string> cells,
        Func<string, string> keyOf,
        Func<string, DateOnly, AvailabilityCell> primary,
        IReadOnlyDictionary<(string Key, DateOnly Date), List<List<DateTime>>> unplaced
    )
    {
        Dictionary<(string Key, DateOnly Date), List<DateTime>> lent = [];
        Dictionary<(string Key, DateOnly Date), int> given = [];
        Dictionary<(string Key, DateOnly Date), int> placed = [];
        HashSet<(string Key, DateOnly Date)> covered = [];
        var candidates = techs
            .Where(t => Availability.BookingWindows(t.Tech.WorkDate).Any())
            .Select(t =>
            {
                var home = keyOf(t.Tech.Region);
                return new Candidate(t, home, [.. t.Tech.SecondaryRegions.Select(keyOf).Where(k => k != home && cells.Contains(k)).Distinct()]);
            })
            .ToList();
        foreach (var day in candidates.GroupBy(c => c.Windows.Tech.WorkDate))
        {
            var date = day.Key;
            Dictionary<string, (int Free, int Bookable)> homes = [];
            (int Free, int Bookable) Home(string key)
            {
                if (!homes.TryGetValue(key, out var counts))
                {
                    var cell = primary(key, date);
                    homes[key] = counts = (cell.Free, cell.Bookable);
                }
                return counts;
            }

            // The home must read Open now and still after the window goes.
            bool CanGive(string home)
            {
                var (free, bookable) = Home(home);
                return InstallAvailability.Status(InstallAvailability.Percent(free, bookable)) == InstallAvailability.Open
                    && InstallAvailability.Status(InstallAvailability.Percent(free - 1, bookable - 1)) == InstallAvailability.Open;
            }

            var borrowers = day.SelectMany(c => c.Wants)
                .Distinct()
                .Where(k => primary(k, date).Status is InstallAvailability.Full or InstallAvailability.NoTechs or InstallAvailability.Closed)
                .Order(StringComparer.Ordinal);
            foreach (var borrower in borrowers)
            {
                var cell = (borrower, date);
                Dictionary<Candidate, OpenWindows> lentBy = [];
                while (
                    day.Where(c => c.Wants.Contains(borrower) && c.Windows.Open.Count > 0 && CanGive(c.Home))
                        .OrderByDescending(c => c.Windows.Open.Count)
                        .ThenBy(c => c.Windows.Tech.TechId, StringComparer.Ordinal)
                        .FirstOrDefault()
                    is { } lender
                )
                {
                    var window = lender.Windows.Open.Min();
                    lender.Windows.Open.Remove(window);
                    var (free, bookable) = Home(lender.Home);
                    homes[lender.Home] = (free - 1, bookable - 1);
                    given[(lender.Home, date)] = given.GetValueOrDefault((lender.Home, date)) + 1;
                    if (!lentBy.TryGetValue(lender, out var pool))
                        lentBy[lender] = pool = new OpenWindows(lender.Windows.Tech, []);
                    pool.Open.Add(window);
                }
                List<DateTime> windowsLent = [.. lentBy.Values.SelectMany(o => o.Open).Order()];
                if (windowsLent.Count > 0)
                    lent[cell] = windowsLent;
                foreach (var windows in unplaced.GetValueOrDefault(cell) ?? [])
                {
                    var hits = InstallAvailability.Take(lentBy.Values, windows);
                    if (hits > 0)
                        placed[cell] = placed.GetValueOrDefault(cell) + hits;
                }
            }
            foreach (var candidate in day.Where(c => c.Windows.Open.Count > 0))
                covered.UnionWith(candidate.Wants.Select(k => (k, date)));
        }
        return new Lending(lent, given, placed, covered);
    }
}
