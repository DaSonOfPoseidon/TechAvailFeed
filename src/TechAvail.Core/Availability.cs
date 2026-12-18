using TechAvail.Core.Parsing;

namespace TechAvail.Core;

public sealed record FreeSlot(
    DateOnly WorkDate,
    string TechId,
    string TechName,
    DateTime OpenFrom,
    DateTime OpenUntil,
    int OpenMinutes,
    string Region,
    string Skills
);

public sealed record TechDay(
    DateOnly WorkDate,
    string TechId,
    string TechName,
    string Region,
    string Skills,
    List<(DateTime Start, DateTime End)> Shifts,
    List<(DateTime Start, DateTime End)> TimeOff,
    List<Block> Work,
    List<FreeSlot> Free,
    double ShiftHours,
    double LunchHours,
    double TimeOffHours,
    double AvailableHours,
    double BookedHours,
    double FreeHours,
    int Jobs,
    int Tickets,
    bool OnTimeOff,
    int FreeWindows,
    int BookableWindows
)
{
    // Starts of the free booking windows (FreeWindows of them); InstallAvailability places unassigned work on them.
    public List<DateTime> FreeWindowStarts { get; init; } = [];

    // Starts of the booking windows wholly inside the tech's available time (BookableWindows of them).
    public List<DateTime> BookableWindowStarts { get; init; } = [];

    // Current names of the regions the tech also covers, without its own region.
    public IReadOnlyList<string> SecondaryRegions { get; init; } = [];
}

public sealed record UnassignedDemand(DateOnly WorkDate, string Region, int Jobs, int Tickets, double Hours);

// Rules: docs/business-rules.md#availability
public static class Availability
{
    // From the feed query, except that a gap starting too soon is clipped, not dropped.
    public const int MinMinutes = 60;
    public const int LeadMinutes = 30;

    // Earlier Saturdays keep the old schedule, so past days don't change.
    public static readonly DateOnly NewSaturdaysFrom = new(2026, 10, 17);

    public static bool OldSaturday(DateOnly workDate) =>
        workDate.DayOfWeek == DayOfWeek.Saturday && workDate < NewSaturdaysFrom;

    // Start hours, from MBSReporter's multiregion rules.
    static readonly int[] WeekdayWindows = [8, 10, 13, 15, 17];
    static readonly int[] SaturdayWindows = [8, 10, 13, 15];
    static readonly int[] OldSaturdayWindows = [9, 11, 14, 16];
    public static readonly TimeSpan WindowLength = TimeSpan.FromHours(2);

    public static IEnumerable<DateTime> BookingWindows(DateOnly workDate) => BookingWindows(workDate, "install");

    // Trouble calls run every day, so the TC calendar's Sunday has the weekday windows.
    public static IEnumerable<DateTime> BookingWindows(DateOnly workDate, string calendar) =>
        (
            workDate.DayOfWeek switch
            {
                DayOfWeek.Sunday => calendar == "tc" ? WeekdayWindows : [],
                DayOfWeek.Saturday => OldSaturday(workDate) ? OldSaturdayWindows : SaturdayWindows,
                _ => WeekdayWindows,
            }
        ).Select(hour => workDate.ToDateTime(new TimeOnly(hour, 0)));

    public const int ExportDays = 21;

    // Every date from start for ExportDays days; a Sunday stays only when someone works it.
    public static List<DateOnly> ExportDates(DateOnly start, IEnumerable<TechDay> days)
    {
        var worked = days.Where(d => d.AvailableHours > 0).Select(d => d.WorkDate).ToHashSet();
        return
        [
            .. Enumerable
                .Range(0, ExportDays)
                .Select(start.AddDays)
                .Where(d => d.DayOfWeek != DayOfWeek.Sunday || worked.Contains(d)),
        ];
    }

    // The feed query's assumed lunch hour.
    static readonly TimeOnly LunchStart = new(12, 0);
    static readonly TimeOnly OldSaturdayLunchStart = new(13, 0);
    static readonly TimeSpan LunchLength = TimeSpan.FromHours(1);

    public static readonly IReadOnlyDictionary<string, string> Calendars = new Dictionary<string, string>
    {
        ["install"] = "shift",
        ["tc"] = "shift_tc",
    };

    // Assigned FIELDBUS work only blocks its tech's time: every other reader picks work by kind and skips these.
    public static readonly string[] BusinessKinds = ["job_business", "ticket_business"];

    // A trouble call blocks a dual tech's install time, but an install doesn't block trouble calls;
    // business work follows the same rule.
    static readonly IReadOnlyDictionary<string, string[]> BusyOn = new Dictionary<string, string[]>
    {
        ["install"] = ["job", "ticket", "time_off", .. BusinessKinds],
        ["tc"] = ["ticket", "time_off", "ticket_business"],
    };

    static readonly string[] JobNotBusy = ["U", "X"];
    static readonly string[] TicketNotBusy = ["C", "D", "H", "R"];

    // Unnecessary/Canceled tasks; Closed/Deleted/Hold/Cleared tickets. A held task stays busy while a
    // held ticket is free, a documented asymmetry.
    public static readonly IReadOnlyDictionary<string, string[]> NotBusy = new Dictionary<string, string[]>
    {
        ["job"] = JobNotBusy,
        ["ticket"] = TicketNotBusy,
        ["job_business"] = JobNotBusy,
        ["ticket_business"] = TicketNotBusy,
    };

    public static List<(DateTime Start, DateTime End)> Merge(IEnumerable<(DateTime Start, DateTime End)> intervals)
    {
        var merged = new List<(DateTime Start, DateTime End)>();
        foreach (var (start, end) in intervals.Order())
        {
            if (merged.Count > 0 && start <= merged[^1].End)
                merged[^1] = (merged[^1].Start, Max(merged[^1].End, end));
            else
                merged.Add((start, end));
        }
        return merged;
    }

    // Both inputs must be merged and sorted.
    public static List<(DateTime Start, DateTime End)> Subtract(
        List<(DateTime Start, DateTime End)> free,
        List<(DateTime Start, DateTime End)> busy
    )
    {
        var result = new List<(DateTime, DateTime)>();
        foreach (var (start, end) in free)
        {
            var cursor = start;
            foreach (var (busyStart, busyEnd) in busy)
            {
                if (busyEnd <= cursor || busyStart >= end)
                    continue;
                if (busyStart > cursor)
                    result.Add((cursor, busyStart));
                cursor = Max(cursor, busyEnd);
            }
            if (cursor < end)
                result.Add((cursor, end));
        }
        return result;
    }

    // Both inputs must be merged and sorted.
    public static List<(DateTime Start, DateTime End)> Intersect(
        List<(DateTime Start, DateTime End)> a,
        List<(DateTime Start, DateTime End)> b
    ) => Subtract(a, Subtract(a, b));

    public static (DateTime Start, DateTime End) Lunch(DateOnly workDate)
    {
        var start = workDate.ToDateTime(OldSaturday(workDate) ? OldSaturdayLunchStart : LunchStart);
        return (start, start + LunchLength);
    }

    public static double Hours(IEnumerable<(DateTime Start, DateTime End)> intervals) =>
        intervals.Sum(i => (i.End - i.Start).TotalSeconds) / 3600;

    public static bool IsBusy(Block block, string calendar = "install") =>
        BusyOn[calendar].Contains(block.Kind)
        && !(NotBusy.TryGetValue(block.Kind, out var statuses) && statuses.Contains(block.Status));

    // Off for the whole shift: nothing left to book, and not just a day with no shift.
    public static bool IsOff(TechDay day) => day.OnTimeOff && day.AvailableHours == 0;

    // A holiday is entered as time off on each tech, so a date counts as closed when this share of its scheduled techs
    // is off (docs/business-rules.md, Closed days).
    public const int ClosedPercent = 90;

    public static HashSet<DateOnly> ClosedDates(IEnumerable<TechDay> days) =>
        [
            .. days
                .Where(d => d.ShiftHours > 0)
                .GroupBy(d => d.WorkDate)
                .Where(g => g.Count(IsOff) * 100 >= g.Count() * ClosedPercent)
                .Select(g => g.Key),
        ];

    // A closure belongs to no tech: its hours come off every tech's shift and leave (docs/business-rules.md, Tech days).
    static List<(DateTime Start, DateTime End)> Closures(IEnumerable<Block> blocks) =>
        Merge(blocks.Where(b => b.Kind == "closed").Select(b => (b.StartsAt, b.EndsAt)));

    // Busy blocks are per tech, not per day: time off can span days. A shift with no region is a data
    // issue (Diagnostics' tech_no_region), not capacity: no region could book it.
    static (OrderedDictionary<(string, DateOnly), List<Block>>, OrderedDictionary<string, List<Block>>) Group(
        IEnumerable<Block> blocks,
        string calendar
    )
    {
        var shiftKind = Calendars[calendar];
        var shifts = new OrderedDictionary<(string, DateOnly), List<Block>>();
        var busy = new OrderedDictionary<string, List<Block>>();
        foreach (var block in blocks)
        {
            if (block.Kind == shiftKind)
            {
                if (block.Region.Length > 0)
                    Add(shifts, (block.TechId, block.WorkDate), block);
            }
            else if (IsBusy(block, calendar))
                Add(busy, block.TechId, block);
        }
        return (shifts, busy);
    }

    static void Add<TKey>(OrderedDictionary<TKey, List<Block>> groups, TKey key, Block block)
        where TKey : notnull
    {
        if (!groups.TryGetValue(key, out var list))
            groups.Add(key, list = []);
        list.Add(block);
    }

    // now is naive local time, like the block timestamps.
    public static List<FreeSlot> FreeSlots(
        IReadOnlyList<Block> blocks,
        DateTime now,
        int minMinutes = MinMinutes,
        int leadMinutes = LeadMinutes,
        bool withLunch = true,
        string calendar = "install"
    )
    {
        var (shifts, busy) = Group(blocks, calendar);
        var closures = Closures(blocks);
        var earliest = Earliest(now, leadMinutes);
        var minimum = TimeSpan.FromMinutes(minMinutes);
        var slots = new List<FreeSlot>();
        foreach (var ((techId, workDate), segments) in shifts)
        {
            var working = Subtract(Merge(segments.Select(s => (s.StartsAt, s.EndsAt))), closures);
            var taken = busy.GetValueOrDefault(techId, []).Select(b => (b.StartsAt, b.EndsAt)).ToList();
            if (withLunch)
                taken.Add(Lunch(workDate));
            foreach (var (gapStart, end) in Subtract(working, Merge(taken)))
            {
                var start = Max(gapStart, earliest);
                if (end - start < minimum)
                    continue;
                var first = segments[0];
                slots.Add(
                    new FreeSlot(
                        workDate,
                        techId,
                        first.TechName,
                        start,
                        end,
                        (int)Math.Round((end - start).TotalSeconds / 60, MidpointRounding.ToEven),
                        first.Region,
                        first.Skills
                    )
                );
            }
        }
        return
        [
            .. slots
                .OrderBy(s => s.WorkDate)
                .ThenBy(s => s.TechName, StringComparer.Ordinal)
                .ThenBy(s => s.OpenFrom),
        ];
    }

    // Rounded up to the whole minute so clipped slots don't start at 17:00:51.
    public static DateTime Earliest(DateTime now, int leadMinutes = LeadMinutes)
    {
        var earliest = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute).AddMinutes(leadMinutes);
        return now.Ticks % TimeSpan.TicksPerMinute != 0 ? earliest.AddMinutes(1) : earliest;
    }

    public static bool HasAnySkill(string skills, string[] codes) =>
        skills.Split(',').Any(s => codes.Contains(s.Trim().ToUpperInvariant()));

    // available must be merged and sorted.
    public static (List<DateTime> FreeStarts, List<DateTime> BookableStarts) Windows(
        DateOnly workDate,
        List<(DateTime Start, DateTime End)> available,
        IReadOnlyList<Block> work,
        DateTime now,
        string calendar = "install"
    )
    {
        var earliest = Earliest(now, LeadMinutes);
        List<DateTime> free = [];
        List<DateTime> bookable = [];
        foreach (var start in BookingWindows(workDate, calendar).Where(s => s >= earliest))
        {
            List<(DateTime, DateTime)> window = [(start, start + WindowLength)];
            if (Subtract(window, available).Count != 0)
                continue;
            bookable.Add(start);
            if (!work.Any(b => b.StartsAt < start + WindowLength && b.EndsAt > start))
                free.Add(start);
        }
        return (free, bookable);
    }

    static (DateTime, DateTime) DaySpan(DateOnly workDate)
    {
        var start = workDate.ToDateTime(TimeOnly.MinValue);
        return (start, start.AddDays(1));
    }

    public static List<TechDay> TechDays(
        IReadOnlyList<Block> blocks,
        DateTime now,
        DateOnly? start = null,
        DateOnly? end = null,
        string calendar = "install"
    )
    {
        var (shifts, busy) = Group(blocks, calendar);
        var closures = Closures(blocks);
        var scheduled = shifts.Keys.Select(k => k.Item1).ToHashSet();
        var onAny = blocks.Where(b => Calendars.Values.Contains(b.Kind)).Select(b => b.TechId).ToHashSet();
        bool Belongs(string techId) =>
            scheduled.Contains(techId) || (calendar == "install" && !onAny.Contains(techId));

        var shiftDates = shifts.Keys.Select(k => k.Item2).ToList();
        var from = start ?? (shiftDates.Count > 0 ? shiftDates.Min() : null);
        var to = end ?? (shiftDates.Count > 0 ? shiftDates.Max() : null);
        if (from is not { } first || to is not { } last)
            return [];
        var free = new Dictionary<(string, DateOnly), List<FreeSlot>>();
        foreach (var slot in FreeSlots(blocks, now, calendar: calendar))
        {
            if (!free.TryGetValue((slot.TechId, slot.WorkDate), out var list))
                free[(slot.TechId, slot.WorkDate)] = list = [];
            list.Add(slot);
        }

        var keys = shifts.Keys.Where(k => first <= k.Item2 && k.Item2 <= last).ToHashSet();
        var names = new Dictionary<string, string>();
        foreach (var (techId, techBlocks) in busy)
        {
            foreach (var block in techBlocks)
            {
                names.TryAdd(techId, block.TechName);
                if (block.Kind != "time_off" || !Belongs(techId))
                    continue;
                var day = Max(DateOnly.FromDateTime(block.StartsAt), first);
                var stop = Min(DateOnly.FromDateTime(block.EndsAt), last);
                for (; day <= stop; day = day.AddDays(1))
                    keys.Add((techId, day));
            }
        }
        var home = new Dictionary<string, Block>();
        foreach (var key in shifts.Keys.OrderBy(k => k.Item1, StringComparer.Ordinal).ThenBy(k => k.Item2))
            home.TryAdd(key.Item1, shifts[key][0]);

        var days = new List<TechDay>();
        foreach (var (techId, workDate) in keys)
        {
            var segments = shifts.GetValueOrDefault((techId, workDate), []);
            var shift = Merge(segments.Select(s => (s.StartsAt, s.EndsAt)));
            var working = Subtract(shift, closures);
            var techBlocks = busy.GetValueOrDefault(techId, []);
            List<(DateTime, DateTime)> span = [DaySpan(workDate)];
            var leave = Subtract(Merge(techBlocks.Where(b => b.Kind == "time_off").Select(b => (b.StartsAt, b.EndsAt))), closures);
            var lunchTaken = Intersect(working, [Lunch(workDate)]);
            var off = Intersect(working, leave);
            var available = Subtract(working, Merge(lunchTaken.Concat(off)));
            var work = techBlocks
                .Where(b => b.Kind != "time_off" && Intersect(span, [(b.StartsAt, b.EndsAt)]).Count > 0)
                .ToList();
            var booked = Intersect(available, Merge(work.Select(b => (b.StartsAt, b.EndsAt))));
            var slots = free.GetValueOrDefault((techId, workDate), []);
            var info = segments.Count > 0 ? segments[0] : home.GetValueOrDefault(techId);
            var (freeStarts, bookableStarts) = Windows(workDate, available, work, now, calendar);
            days.Add(
                new TechDay(
                    workDate,
                    techId,
                    info?.TechName ?? names.GetValueOrDefault(techId, techId),
                    info?.Region ?? "",
                    info?.Skills ?? "",
                    working,
                    Intersect(span, leave),
                    [
                        .. work.OrderBy(b => b.StartsAt)
                            .ThenBy(b => b.Kind, StringComparer.Ordinal)
                            .ThenBy(b => b.RefId, StringComparer.Ordinal),
                    ],
                    slots,
                    Math.Round(Hours(working), 2),
                    Math.Round(Hours(lunchTaken), 2),
                    Math.Round(Hours(off), 2),
                    Math.Round(Hours(available), 2),
                    Math.Round(Hours(booked), 2),
                    Math.Round((double)slots.Sum(s => s.OpenMinutes) / 60, 2),
                    work.Where(b => b.Kind == "job").Select(b => b.RefId).Distinct().Count(),
                    work.Where(b => b.Kind == "ticket").Select(b => b.RefId).Distinct().Count(),
                    off.Count > 0 || (shift.Count == 0 && Intersect(span, leave).Count > 0),
                    freeStarts.Count,
                    bookableStarts.Count
                )
                {
                    FreeWindowStarts = freeStarts,
                    BookableWindowStarts = bookableStarts,
                    SecondaryRegions = SecondaryRegionsOf(info),
                }
            );
        }
        return
        [
            .. days.OrderBy(d => d.WorkDate)
                .ThenBy(d => d.TechName, StringComparer.Ordinal)
                .ThenBy(d => d.TechId, StringComparer.Ordinal),
        ];
    }

    // Old snapshots still carry renamed regions, so names go through CurrentName before the own-region check.
    static List<string> SecondaryRegionsOf(Block? shift)
    {
        if (shift?.SecondaryRegions is not { } raw)
            return [];
        var own = InstallAvailability.CurrentName(shift.Region);
        return
        [
            .. raw.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(InstallAvailability.CurrentName)
                .Where(name => name != own)
                .Distinct(),
        ];
    }

    public static List<UnassignedDemand> Unassigned(IEnumerable<Block> blocks, DateOnly today)
    {
        var totals = new Dictionary<(DateOnly, string), (int Jobs, int Tickets, double Hours)>();
        foreach (var block in blocks)
        {
            if (!block.Kind.EndsWith("_unassigned", StringComparison.Ordinal) || block.WorkDate < today)
                continue;
            var kind = block.Kind[..^"_unassigned".Length];
            if (NotBusy.TryGetValue(kind, out var statuses) && statuses.Contains(block.Status))
                continue;
            var entry = totals.GetValueOrDefault((block.WorkDate, block.Region));
            if (kind == "job")
                entry.Jobs++;
            else
                entry.Tickets++;
            entry.Hours += (block.EndsAt - block.StartsAt).TotalSeconds / 3600;
            totals[(block.WorkDate, block.Region)] = entry;
        }
        return
        [
            .. totals
                .OrderBy(t => t.Key.Item1)
                .ThenBy(t => t.Key.Item2, StringComparer.Ordinal)
                .Select(t => new UnassignedDemand(t.Key.Item1, t.Key.Item2, t.Value.Jobs, t.Value.Tickets, Math.Round(t.Value.Hours, 2))),
        ];
    }

    static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
