using TechAvail.Core.Parsing;
using Slot = (System.DateOnly Date, string Area, System.DateTime Window);

namespace TechAvail.Core;

// Secondary: techs of other areas lent to this row. Lent: its own techs lent away.
public sealed record WindowRow(DateOnly Date, string Area, DateTime Window, int Available, int Unassigned, bool Mdu, int Secondary = 0, int Lent = 0)
{
    public int Net => Available + Secondary - Lent - Unassigned;
}

// Rules: docs/business-rules.md#window-summary-q778
public static class WindowSummary
{
    static readonly TimeSpan MinOverlap = TimeSpan.FromMinutes(Availability.MinMinutes);
    static readonly TimeSpan MduJob = TimeSpan.FromHours(1);
    static readonly string[] MduSkills = ["MDU"];

    static TimeSpan Overlap(DateTime start, DateTime end, DateTime from, DateTime until) =>
        (end < until ? end : until) - (start > from ? start : from);

    static IEnumerable<DateTime> Windows(DateOnly date, string calendar, DateTime earliest) =>
        Availability.BookingWindows(date, calendar).Where(w => w + Availability.WindowLength - (w > earliest ? w : earliest) >= MinOverlap);

    // Pass the days and demand of every area, filtered only by skill: a region filter picks the area shown, but techs of
    // other areas lend to it. A territory inside a group trims that area to the territory, as InstallAvailability does.
    public static List<WindowRow> Build(
        IEnumerable<TechDay> days,
        IEnumerable<Block> demand,
        IReadOnlyList<DateOnly> dates,
        DateTime now,
        string calendar = "install",
        string? region = null,
        IReadOnlySet<DateOnly>? closedDates = null
    )
    {
        var earliest = Availability.Earliest(now);
        var wanted = dates.ToHashSet();
        bool Kept(string territory) =>
            region is null || InstallAvailability.AreaFor(territory) != InstallAvailability.AreaFor(region) || InstallAvailability.InRegion(territory, region);
        var scheduled = new HashSet<Slot>();
        // Each free tech with the areas it lists as secondary, other than its own.
        var available = new Dictionary<Slot, Dictionary<string, HashSet<string>>>();
        var mdu = new Dictionary<Slot, HashSet<string>>();
        var unassigned = new Dictionary<Slot, int>();

        // A tech who is off all shift on a closed date is not part of the day, so it adds no row.
        bool Closed(TechDay day) => closedDates?.Contains(day.WorkDate) == true && Availability.IsOff(day);
        foreach (var day in days.Where(d => d.Region.Length > 0 && wanted.Contains(d.WorkDate) && Kept(d.Region) && !Closed(d)))
        {
            var area = InstallAvailability.AreaFor(day.Region);
            var listed = day.SecondaryRegions.Select(InstallAvailability.AreaFor).Where(a => a != area).ToHashSet();
            var hourJobs = Availability.HasAnySkill(day.Skills, MduSkills);
            foreach (var window in Windows(day.WorkDate, calendar, earliest))
            {
                var key = (day.WorkDate, area, window);
                var end = window + Availability.WindowLength;
                var from = window > earliest ? window : earliest;
                if (day.Shifts.Any(s => Overlap(s.Start, s.End, from, end) >= MinOverlap))
                    scheduled.Add(key);
                if (day.Free.Any(f => Overlap(f.OpenFrom, f.OpenUntil, window, end) >= MinOverlap))
                {
                    if (!available.TryGetValue(key, out var techs))
                        available[key] = techs = [];
                    techs.TryAdd(day.TechId, listed);
                }
                if (
                    hourJobs
                    && day.Free.Any(f => (f.OpenFrom > window ? f.OpenFrom : window) is var start && start < end && start + MduJob <= f.OpenUntil)
                )
                {
                    if (!mdu.TryGetValue(key, out var openings))
                        mdu[key] = openings = [];
                    openings.Add(day.TechId);
                }
            }
        }

        var work = demand
            .Where(b => b.Region.Length > 0 && wanted.Contains(b.WorkDate) && Kept(b.Region))
            .DistinctBy(b => (b.Kind, b.RefId, b.StartsAt, b.EndsAt));
        foreach (var block in work)
        {
            var window = Windows(block.WorkDate, calendar, earliest)
                .Where(w => w < block.EndsAt && w + Availability.WindowLength > block.StartsAt)
                .Select(w => (DateTime?)w)
                .FirstOrDefault();
            if (window is { } w)
            {
                var key = (block.WorkDate, InstallAvailability.AreaFor(block.Region), w);
                unassigned[key] = unassigned.GetValueOrDefault(key) + 1;
            }
        }

        var keys = scheduled
            .Union(available.Keys)
            .Union(unassigned.Keys)
            .OrderBy(k => k.Date)
            .ThenBy(k => k.Area, StringComparer.Ordinal)
            .ThenBy(k => k.Window)
            .ToList();
        var secondary = Lend(keys, available, unassigned, closedDates);
        var shown = region is null ? null : InstallAvailability.AreaFor(region);
        return
        [
            .. keys
                .Where(k => shown is null || k.Area == shown)
                .Select(k =>
                {
                    var (borrowed, lent) = secondary[k];
                    // A lent tech takes its MDU opening to the area it lends to.
                    var openings = mdu.GetValueOrDefault(k)?.Any(t => !lent.Contains(t)) == true
                        || borrowed.Any(b => mdu.GetValueOrDefault(b.Home)?.Contains(b.TechId) == true);
                    return new WindowRow(
                        k.Date,
                        k.Area,
                        k.Window,
                        available.GetValueOrDefault(k)?.Count ?? 0,
                        unassigned.GetValueOrDefault(k),
                        openings,
                        borrowed.Count,
                        lent.Count
                    );
                }),
        ];
    }

    // Rules: docs/business-rules.md#secondary-regions-in-the-summary. Only rows that exist borrow, or the lent tech
    // would leave its home row and show nowhere. A closed date lends nothing: whoever works it is on call.
    static Dictionary<Slot, (List<(Slot Home, string TechId)> Borrowed, HashSet<string> Lent)> Lend(
        List<Slot> keys,
        Dictionary<Slot, Dictionary<string, HashSet<string>>> available,
        Dictionary<Slot, int> unassigned,
        IReadOnlySet<DateOnly>? closedDates
    )
    {
        var borrowed = keys.ToDictionary(k => k, _ => new List<(Slot Home, string TechId)>());
        var lent = keys.ToDictionary(k => k, _ => new HashSet<string>(StringComparer.Ordinal));
        int Net(Slot key) =>
            (available.GetValueOrDefault(key)?.Count ?? 0) + borrowed[key].Count - lent[key].Count - unassigned.GetValueOrDefault(key);

        foreach (var window in keys.Where(k => closedDates?.Contains(k.Date) != true).GroupBy(k => (k.Date, k.Window)))
        {
            var rows = window.ToList();
            var deficits = rows.Where(k => Net(k) <= 0).ToList();
            var homes = rows.Except(deficits).Where(available.ContainsKey).ToList();
            var spent = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in deficits)
            {
                var lenders = homes
                    .SelectMany(h => available[h].Where(t => t.Value.Contains(key.Area)).Select(t => (Home: h, TechId: t.Key)))
                    .OrderBy(l => l.TechId, StringComparer.Ordinal);
                foreach (var (home, techId) in lenders)
                {
                    if (spent.Contains(techId) || Net(home) <= 1)
                        continue;
                    spent.Add(techId);
                    lent[home].Add(techId);
                    borrowed[key].Add((home, techId));
                }
            }
        }
        return keys.ToDictionary(k => k, k => (borrowed[k], lent[k]));
    }
}
