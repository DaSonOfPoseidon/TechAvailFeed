using TechAvail.Core.Parsing;
using Slot = (System.DateOnly Date, string Area, System.DateTime Window);

namespace TechAvail.Core;

// Secondary: techs of other areas lent to this row. Lent: its own techs lent away. SecondaryCover: Net is 0 or less,
// but a tech who lists the area as a secondary region is still free in the window.
public sealed record WindowRow(
    DateOnly Date,
    string Area,
    DateTime Window,
    int Available,
    int Unassigned,
    bool Mdu,
    int Secondary = 0,
    int Lent = 0,
    bool SecondaryCover = false
)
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

    // Trouble calls run every day, so the TC calendar's Sunday uses the weekday windows.
    static IEnumerable<DateTime> Windows(DateOnly date, string calendar, DateTime earliest) =>
        (
            calendar == "tc" && date.DayOfWeek == DayOfWeek.Sunday
                ? Availability.BookingWindows(date.AddDays(1)).Select(w => w.AddDays(-1))
                : Availability.BookingWindows(date)
        ).Where(w => w + Availability.WindowLength - (w > earliest ? w : earliest) >= MinOverlap);

    // Pass the days and demand of every area, filtered only by skill: a region filter picks the area shown, but techs of
    // other areas lend to it. A territory inside a group trims that area to the territory, as InstallAvailability does.
    public static List<WindowRow> Build(
        IEnumerable<TechDay> days,
        IEnumerable<Block> demand,
        IReadOnlyList<DateOnly> dates,
        DateTime now,
        string calendar = "install",
        string? region = null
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

        foreach (var day in days.Where(d => d.Region.Length > 0 && wanted.Contains(d.WorkDate) && Kept(d.Region)))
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
        var secondary = Lend(keys, available, unassigned);
        var shown = region is null ? null : InstallAvailability.AreaFor(region);
        return
        [
            .. keys
                .Where(k => shown is null || k.Area == shown)
                .Select(k =>
                {
                    var (borrowed, lent, covered) = secondary[k];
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
                        lent.Count,
                        covered
                    );
                }),
        ];
    }

    // Rules: docs/business-rules.md#secondary-regions-in-the-summary. Only rows that exist borrow, or the lent tech
    // would leave its home row and show nowhere.
    static Dictionary<Slot, (List<(Slot Home, string TechId)> Borrowed, HashSet<string> Lent, bool Covered)> Lend(
        List<Slot> keys,
        Dictionary<Slot, Dictionary<string, HashSet<string>>> available,
        Dictionary<Slot, int> unassigned
    )
    {
        var borrowed = keys.ToDictionary(k => k, _ => new List<(Slot Home, string TechId)>());
        var lent = keys.ToDictionary(k => k, _ => new HashSet<string>(StringComparer.Ordinal));
        var covered = new HashSet<Slot>();
        int Net(Slot key) =>
            (available.GetValueOrDefault(key)?.Count ?? 0) + borrowed[key].Count - lent[key].Count - unassigned.GetValueOrDefault(key);

        foreach (var window in keys.GroupBy(k => (k.Date, k.Window)))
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
            foreach (var key in deficits.Where(k => Net(k) <= 0))
                if (rows.Any(h => h.Area != key.Area && available.GetValueOrDefault(h) is { } techs && techs.Any(t => !spent.Contains(t.Key) && t.Value.Contains(key.Area))))
                    covered.Add(key);
        }
        return keys.ToDictionary(k => k, k => (borrowed[k], lent[k], covered.Contains(k)));
    }
}
