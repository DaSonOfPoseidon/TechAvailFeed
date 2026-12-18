using System.Globalization;
using TechAvail.Core.Parsing;

namespace TechAvail.Core;

// Borrowed: booking windows lent by techs whose secondary region is this area.
public sealed record AvailabilityCell(int Free, int Bookable, double? Share, string Status, int Borrowed = 0);

public sealed record AvailabilityRow(string Area, List<AvailabilityCell> Days, AvailabilityCell Total);

// WindowStarts: the start hours of the booking windows some tech in the grid's areas and days could take, sorted.
public sealed record InstallGrid(List<DateOnly> Days, List<AvailabilityRow> Rows, List<string> Exceptions, List<int> WindowStarts);

// Start: the week's first calendar date, which a grid with an unworked Sunday there doesn't show. Total covers Days only.
public sealed record InstallWeek(DateOnly Start, List<DateOnly> Days, List<AvailabilityRow> Rows);

// Rules: docs/business-rules.md#install-availability-vp-update
public static class InstallAvailability
{
    public const string Title = "Residential Install Availability";

    public const int ExceptionDays = 2;

    public const double LimitedBelow = 0.30;

    public const string Open = "Open";
    public const string Limited = "Limited";
    public const string Full = "Full";

    // Every tech the area has that day is on time off (TechDay.OnTimeOff, which includes a day off with no shift), on a day
    // that isn't closed.
    public const string NoTechs = "No Techs";

    // No tech is scheduled there, nearly every tech is off (Availability.ClosedDates), or it isn't a booking day (Sunday).
    public const string Closed = "Closed";

    // Any other territory is an area of its own, so a region MBS adds needs no change here. A rename goes in Renamed.
    public static readonly (string Area, string[] Territories)[] Areas =
    [
        ("Central MO", ["Columbia Core", "Jefferson City Area", "Boonville-Fayette", "Moberly-Mexico Corridor", "Lake Ozark Area"]),
        ("STL Area", ["St Louis West", "Illinois Metro East", "Illinois South", "Troy-Wentzville"]),
        ("WKLS", ["Warrensburg-Knob Noster", "Sedalia-La Monte"]),
        ("KC Area", ["Harrisonville-Pleasant Hill", "Oak Grove-Odessa", "Clinton-Butler"]),
    ];

    static readonly Dictionary<string, string> AreaOf = Areas
        .SelectMany(a => a.Territories.Select(t => (Territory: t, a.Area)))
        .ToDictionary(p => p.Territory, p => p.Area);

    // Past snapshots still carry a territory's name from before MBS renamed it. Areas and StatusUpdate.Regions are
    // printed in the exports, so old names stay out of them.
    static readonly Dictionary<string, string> Renamed = new() { ["Lamar-Webb City"] = "Nevada-Lamar" };

    public static string CurrentName(string territory) => Renamed.GetValueOrDefault(territory, territory);

    public static string AreaFor(string territory)
    {
        var current = CurrentName(territory);
        return AreaOf.GetValueOrDefault(current, current);
    }

    // A region filter takes a territory or an area name, either by the name the feed sent or the current one. A territory
    // inside a group still selects only itself.
    public static bool InRegion(string territory, string filter) => CurrentName(territory) == CurrentName(filter) || AreaFor(territory) == filter;

    // Rounded half up like Excel's "0%", in integers: in doubles 29/200 * 100 falls just under 14.5.
    public static int Percent(int free, int bookable) => bookable > 0 ? (200 * free + bookable) / (2 * bookable) : 0;

    // Classified by the percent shown, so 0.4% is Full and 29.6% is Open.
    public static string Status(int percent) =>
        percent == 0 ? Full
        : percent < (int)Math.Round(LimitedBelow * 100) ? Limited
        : Open;

    static AvailabilityCell Cell(int free, int bookable, string? status = null)
    {
        if (status is not null)
            return new(free, bookable, null, status);
        double share = bookable > 0 ? (double)free / bookable : 0;
        return new(free, bookable, share, Status(Percent(free, bookable)));
    }

    static AvailabilityCell DayCell(DateOnly date, List<TechDay> techs, int used, bool closed)
    {
        if (!Availability.BookingWindows(date).Any())
            return Cell(0, 0, Closed);
        if (techs.Any(t => t.AvailableHours > 0 || t.BookableWindows > 0))
            return Cell(Math.Max(0, techs.Sum(t => t.FreeWindows) - used), techs.Sum(t => t.BookableWindows));
        return Cell(0, 0, !closed && techs.Any(t => t.OnTimeOff) ? NoTechs : Closed);
    }

    // Used: free windows taken per cell and day. Spare: every tech-day's windows still free. Unplaced: per cell and
    // day, the windows of each job or ticket that found no free window, in placement order.
    sealed record Placement(
        Dictionary<(string Key, DateOnly Date), int> Used,
        List<OpenWindows> Spare,
        Dictionary<(string Key, DateOnly Date), List<List<DateTime>>> Unplaced
    );

    // Takes the windows from the one tech that has most of them open (then the one with the fewest open, then by
    // id) and returns how many it took, 0 when no tech has any open.
    internal static int Take(IEnumerable<OpenWindows> techs, List<DateTime> windows)
    {
        var best = techs
            .Select(t => new { Tech = t, Hits = windows.Count(t.Open.Contains) })
            .Where(t => t.Hits > 0)
            .OrderByDescending(t => t.Hits)
            .ThenBy(t => t.Tech.Open.Count)
            .ThenBy(t => t.Tech.Tech.TechId, StringComparer.Ordinal)
            .FirstOrDefault();
        if (best is null)
            return 0;
        best.Tech.Open.ExceptWith(windows);
        return best.Hits;
    }

    // Unassigned work will land in an open slot if one exists, so each job or ticket takes the free windows it is
    // scheduled in from one tech in its cell. Longest first, so a short job doesn't break up a tech a longer one
    // needs. Pass demand already filtered (CapacityRollup.UnassignedWork).
    static Placement Place(
        Dictionary<(string Key, DateOnly Date), List<TechDay>> byCell,
        IEnumerable<Block> demand,
        HashSet<DateOnly> wanted,
        Func<string, string> keyOf
    )
    {
        var open = byCell.ToDictionary(c => c.Key, c => c.Value.Select(t => new OpenWindows(t, t.FreeWindowStarts)).ToList());
        var used = new Dictionary<(string Key, DateOnly Date), int>();
        var unplaced = new Dictionary<(string Key, DateOnly Date), List<List<DateTime>>>();
        var work = demand
            .Where(b => b.Region.Length > 0 && wanted.Contains(b.WorkDate))
            .DistinctBy(b => (b.Kind, b.RefId, b.StartsAt, b.EndsAt))
            .Select(b => (Block: b, Windows: Availability.BookingWindows(b.WorkDate).Where(w => w < b.EndsAt && w + Availability.WindowLength > b.StartsAt).ToList()))
            .Where(w => w.Windows.Count > 0)
            .OrderByDescending(w => w.Block.EndsAt - w.Block.StartsAt)
            .ThenBy(w => w.Block.StartsAt)
            .ThenBy(w => w.Block.RefId, StringComparer.Ordinal)
            .ThenBy(w => w.Block.Kind, StringComparer.Ordinal);
        foreach (var (block, windows) in work)
        {
            var cell = (keyOf(block.Region), block.WorkDate);
            var hits = open.TryGetValue(cell, out var techs) ? Take(techs, windows) : 0;
            if (hits > 0)
                used[cell] = used.GetValueOrDefault(cell) + hits;
            else
            {
                if (!unplaced.TryGetValue(cell, out var windowsOf))
                    unplaced[cell] = windowsOf = [];
                windowsOf.Add(windows);
            }
        }
        return new Placement(used, [.. open.Values.SelectMany(t => t)], unplaced);
    }

    static AvailabilityCell Settled(AvailabilityCell primary, Lending lending, (string Area, DateOnly Date) cell)
    {
        var (lent, given, placed) = (lending.Lent.GetValueOrDefault(cell)?.Count ?? 0, lending.Given.GetValueOrDefault(cell), lending.Placed.GetValueOrDefault(cell));
        return lent > 0 || given > 0 ? Cell(primary.Free - given + lent - placed, primary.Bookable - given + lent) with { Borrowed = lent } : primary;
    }

    static AvailabilityCell Total(List<AvailabilityCell> cells) =>
        cells.All(c => c.Share is null)
            ? Cell(0, 0, cells.Any(c => c.Status == NoTechs) ? NoTechs : Closed)
            : Cell(cells.Sum(c => c.Free), cells.Sum(c => c.Bookable)) with { Borrowed = cells.Sum(c => c.Borrowed) };

    // A cell is a key from keyOf and a day: AreaFor on the sheet; on the calendar, that or the territory's CurrentName.
    sealed record Pass(Dictionary<(string Key, DateOnly Date), List<TechDay>> ByCell, Func<string, DateOnly, AvailabilityCell> Primary, Lending Lending);

    static Pass Settle(
        IEnumerable<TechDay> techDays,
        IEnumerable<Block> demand,
        HashSet<DateOnly> wanted,
        string? region,
        Func<string, string> keyOf,
        IReadOnlySet<DateOnly>? closedDates = null,
        IEnumerable<string>? regions = null
    )
    {
        closedDates ??= new HashSet<DateOnly>();
        // A territory filter inside a group shows only that territory's techs and work; other cells stay whole, since
        // their techs can lend to the shown one.
        bool Kept(string territory) => region is null || keyOf(territory) != keyOf(region) || InRegion(territory, region);
        var shifts = techDays.Where(d => d.Region.Length > 0 && wanted.Contains(d.WorkDate)).ToList();
        var byCell = shifts
            .Where(d => Kept(d.Region))
            .GroupBy(d => (Key: keyOf(d.Region), d.WorkDate))
            .ToDictionary(g => g.Key, g => g.ToList());
        var placement = Place(byCell, demand.Where(b => Kept(b.Region)), wanted, keyOf);
        AvailabilityCell Primary(string key, DateOnly date) =>
            DayCell(date, byCell.GetValueOrDefault((key, date), []), placement.Used.GetValueOrDefault((key, date)), closedDates.Contains(date));
        // Every cell with a row can borrow, whether or not a filter shows it, so the cells come from the untrimmed shifts
        // and a filter adds no borrower: otherwise an area with no shifts would borrow only when asked for.
        var cells = shifts.Select(d => keyOf(d.Region)).Concat(regions?.Select(keyOf) ?? []).ToHashSet();
        // Whoever works a closed day is on call, so their windows stay home.
        var spare = placement.Spare.Where(o => !closedDates.Contains(o.Tech.WorkDate));
        return new Pass(byCell, Primary, SecondaryLending.Lend(spare, cells, keyOf, Primary, placement.Unplaced));
    }

    // Lent: windows each calendar cell borrows from secondary techs (the sheet's Borrowed for that area and date).
    // Given: windows its own techs gave away, which the row stops counting as free.
    public sealed record CalendarLending(Dictionary<(string Key, DateOnly Date), int> Lent, Dictionary<(string Key, DateOnly Date), int> Given);

    // Pass every region's techs and work (after any skill filter), and regions as every region the feed has shifts in.
    // region picks which cells come back; where the calendar and the sheet differ: docs/business-rules.md, "The calendar".
    public static CalendarLending LentWindows(
        IEnumerable<TechDay> techDays,
        IEnumerable<Block> demand,
        IEnumerable<DateOnly> dates,
        bool grouped,
        IEnumerable<string> regions,
        string? region = null,
        IReadOnlySet<DateOnly>? closedDates = null
    )
    {
        Func<string, string> keyOf = grouped ? AreaFor : CurrentName;
        var lending = Settle(techDays, demand, [.. dates], region, keyOf, closedDates, regions).Lending;
        bool Shown((string Key, DateOnly Date) cell) => region is null || InRegion(cell.Key, region) || cell.Key == keyOf(region);
        return new CalendarLending(
            lending.Lent.Where(l => Shown(l.Key)).ToDictionary(l => l.Key, l => l.Value.Count),
            lending.Given.Where(g => Shown(g.Key)).ToDictionary(g => g.Key, g => g.Value)
        );
    }

    // dates are the grid's columns, in order (Availability.ExportDates).
    public static InstallGrid Build(
        IEnumerable<TechDay> techDays,
        IEnumerable<Block> demand,
        IReadOnlyList<DateOnly> dates,
        DateOnly today,
        string? region = null,
        IReadOnlySet<DateOnly>? closedDates = null
    )
    {
        var (byCell, primary, lending) = Settle(techDays, demand, [.. dates], region, AreaFor, closedDates);
        List<string> areas = region is not null ? [AreaFor(region)] : [.. byCell.Keys.Select(k => k.Key).Distinct().Order(StringComparer.Ordinal)];

        List<AvailabilityRow> rows =
        [
            .. areas.Select(area =>
            {
                List<AvailabilityCell> cells = [.. dates.Select(d => Settled(primary(area, d), lending, (area, d)))];
                return new AvailabilityRow(area, cells, Total(cells));
            }),
        ];
        var shown = areas.ToHashSet();
        List<int> starts =
        [
            .. byCell
                .Where(c => shown.Contains(c.Key.Key))
                .SelectMany(c => c.Value.SelectMany(t => t.BookableWindowStarts))
                .Concat(lending.Lent.Where(l => shown.Contains(l.Key.Key)).SelectMany(l => l.Value))
                .Select(s => s.Hour)
                .Distinct()
                .Order(),
        ];
        return new InstallGrid([.. dates], rows, Exceptions([.. dates], today, rows), starts);
    }

    // The grid cut into consecutive seven-day weeks counted from start, each with its own totals. Every week keeps the
    // grid's areas, so a week with no techs shows them closed.
    public static List<InstallWeek> Weeks(InstallGrid grid, DateOnly start) =>
        [
            .. Enumerable
                .Range(0, grid.Days.Count)
                .GroupBy(i => (grid.Days[i].DayNumber - start.DayNumber) / 7)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var indexes = g.ToList();
                    return new InstallWeek(
                        start.AddDays(g.Key * 7),
                        [.. indexes.Select(i => grid.Days[i])],
                        [
                            .. grid.Rows.Select(r =>
                            {
                                List<AvailabilityCell> cells = [.. indexes.Select(i => r.Days[i])];
                                return new AvailabilityRow(r.Area, cells, Total(cells));
                            }),
                        ]
                    );
                }),
        ];

    // "8-10, 10-12, 1-3 and 3-5": each window start as a 12-hour range, the last joined with "and".
    public static string WindowList(IReadOnlyList<int> starts)
    {
        var ranges = starts.Select(h => $"{Clock(h)}-{Clock(h + 2)}").ToList();
        return ranges.Count < 2 ? string.Concat(ranges) : $"{string.Join(", ", ranges[..^1])} and {ranges[^1]}";

        static int Clock(int hour) => (hour + 11) % 12 + 1;
    }

    static readonly string[] Unavailable = [Full, NoTechs, Closed];

    static List<string> Exceptions(List<DateOnly> dates, DateOnly today, List<AvailabilityRow> rows)
    {
        var first = dates.Take(ExceptionDays).ToList();
        var availability =
            dates[0] == today
                ? $"{(first.Count >= ExceptionDays ? "same day/next day" : "same day")} availability"
                : $"availability on {string.Join("/", first.Select(d => d.ToString("ddd M/d", CultureInfo.InvariantCulture)))}";
        var notes = first
            .Select(
                (date, i) =>
                    (
                        date,
                        Lines: rows.All(r => r.Days[i].Status == Closed)
                            ? [$"All areas - {Closed}"]
                            : rows.Where(r => Unavailable.Contains(r.Days[i].Status)).Select(r => $"{r.Area} - {r.Days[i].Status}").ToList()
                    )
            )
            .Where(d => d.Lines.Count > 0)
            .ToList();
        if (notes.Count == 0)
            return [$"All areas have {availability}."];
        List<string> lines = [$"All areas have {availability} with the following notes/exceptions:"];
        foreach (var (date, notesFor) in notes)
            lines.AddRange(["", date.ToString("dddd M/d", CultureInfo.InvariantCulture), .. notesFor]);
        return lines;
    }
}
