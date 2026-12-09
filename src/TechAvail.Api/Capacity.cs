using System.Text.Json.Serialization;
using TechAvail.Core;
using TechAvail.Core.Parsing;

namespace TechAvail.Api;

public class Capacity
{
    public int TechsOn { get; set; }
    public int TechsOff { get; set; }
    public double ShiftH { get; set; }
    public double AvailableH { get; set; }
    public double BookedH { get; set; }
    public double FreeH { get; set; }

    // Booking windows: bookable lie wholly inside a tech's available time, free have no work in them, booked is the rest.
    public int BookableSlots { get; set; }
    public int BookedSlots { get; set; }
    public int FreeSlots { get; set; }
    public int Jobs { get; set; }
    public int Tickets { get; set; }
    public int UnassignedJobs { get; set; }
    public int UnassignedTickets { get; set; }
    public int Unassigned => UnassignedJobs + UnassignedTickets;
    public double UnassignedH { get; set; }

    // Set by Finish(): booked / bookable slots, and what is left once unassigned work is placed.
    public double? Utilization { get; set; }
    public int NetSlots { get; set; }
    public double NetH { get; set; }

    public void AddDay(TechDay day)
    {
        TechsOn += day.BookableWindows > 0 ? 1 : 0;
        TechsOff += day.OnTimeOff ? 1 : 0;
        ShiftH += day.ShiftHours;
        AvailableH += day.AvailableHours;
        BookedH += day.BookedHours;
        FreeH += day.FreeHours;
        BookableSlots += day.BookableWindows;
        BookedSlots += day.BookableWindows - day.FreeWindows;
        FreeSlots += day.FreeWindows;
        Jobs += day.Jobs;
        Tickets += day.Tickets;
    }

    public void AddDemand(Block block)
    {
        if (block.Kind == "job_unassigned")
            UnassignedJobs++;
        else
            UnassignedTickets++;
        UnassignedH += (block.EndsAt - block.StartsAt).TotalSeconds / 3600;
    }

    public Capacity Finish()
    {
        ShiftH = Math.Round(ShiftH, 2);
        AvailableH = Math.Round(AvailableH, 2);
        BookedH = Math.Round(BookedH, 2);
        FreeH = Math.Round(FreeH, 2);
        UnassignedH = Math.Round(UnassignedH, 2);
        Utilization = SlotUtilization();
        NetSlots = FreeSlots - UnassignedJobs - UnassignedTickets;
        NetH = Math.Round(FreeH - UnassignedH, 2);
        return this;
    }

    double? SlotUtilization() => BookableSlots != 0 ? Math.Round((double)BookedSlots / BookableSlots, 3) : null;

    protected void CopyTo(Capacity other)
    {
        other.TechsOn = TechsOn;
        other.TechsOff = TechsOff;
        other.ShiftH = ShiftH;
        other.AvailableH = AvailableH;
        other.BookedH = BookedH;
        other.FreeH = FreeH;
        other.BookableSlots = BookableSlots;
        other.BookedSlots = BookedSlots;
        other.FreeSlots = FreeSlots;
        other.Jobs = Jobs;
        other.Tickets = Tickets;
        other.UnassignedJobs = UnassignedJobs;
        other.UnassignedTickets = UnassignedTickets;
        other.UnassignedH = UnassignedH;
        other.Utilization = Utilization;
        other.NetSlots = NetSlots;
        other.NetH = NetH;
    }

    public DatedCapacity ForDate(DateOnly date)
    {
        var row = new DatedCapacity { Date = date };
        CopyTo(row);
        return row;
    }

    // given: windows this row's techs lent to other rows, no longer free here.
    public RegionCapacity ForRegion(string region, int secondarySlots = 0, int given = 0)
    {
        var row = new RegionCapacity { Region = region, SecondarySlots = secondarySlots };
        CopyTo(row);
        // A lent window is free at home, so it leaves bookable too and isn't read as booked.
        row.FreeSlots -= given;
        row.BookableSlots -= given;
        row.NetSlots -= given;
        row.Utilization = row.SlotUtilization();
        return row;
    }
}

public sealed class RegionCapacity : Capacity
{
    [JsonPropertyOrder(-1)]
    public string Region { get; init; } = "";

    // Windows this row borrows from techs whose secondary region it is. They are not in free_slots, which drops by what
    // a row lends, so a window shows once; the day's totals still count each at its home.
    public int SecondarySlots { get; init; }
}

public sealed class DatedCapacity : Capacity
{
    [JsonPropertyOrder(-1)]
    public DateOnly Date { get; init; }
}

public sealed record CalendarEntry(DateOnly Date, Capacity Totals, List<RegionCapacity> ByRegion);

// A region's sums over a whole range. Head counts don't add up across days: summed, they are
// tech-days, so techs_on is left out and techs_off becomes tech_days_off.
public sealed record RegionTotal(
    string Region,
    double ShiftH,
    double AvailableH,
    double BookedH,
    double FreeH,
    int BookableSlots,
    int BookedSlots,
    int FreeSlots,
    int Jobs,
    int Tickets,
    int UnassignedJobs,
    int UnassignedTickets,
    double UnassignedH,
    double? Utilization,
    int NetSlots,
    double NetH,
    int TechDaysOff
)
{
    public int Unassigned => UnassignedJobs + UnassignedTickets;
}

public static class CapacityRollup
{
    public static bool HasSkill(string skills, string skill) =>
        skills.Split(',').Select(s => s.Trim().ToUpperInvariant()).Contains(skill.ToUpperInvariant());

    public static List<TechDay> FilterDays(IEnumerable<TechDay> days, string? region, string? skill) =>
        [.. days.Where(d => (region is null || InstallAvailability.InRegion(d.Region, region)) && (skill is null || HasSkill(d.Skills, skill)))];

    // Live jobs and tickets with no tech yet, by the region their address maps to. A skill filter
    // keeps only work needing that skill; work with no skill yet shows unfiltered, and in the
    // job_no_skill diagnostic. TC-department work is the TC calendar's demand; everything else is
    // install's.
    public static List<Block> UnassignedWork(
        IEnumerable<Block> blocks,
        DateOnly start,
        DateOnly end,
        string? region = null,
        string? skill = null,
        string calendar = "install"
    )
    {
        var found = new List<Block>();
        foreach (var block in blocks)
        {
            if (!block.Kind.EndsWith("_unassigned", StringComparison.Ordinal) || block.WorkDate < start || block.WorkDate > end)
                continue;
            var kind = block.Kind[..^"_unassigned".Length];
            if ((block.Department == "TC") != (calendar == "tc"))
                continue;
            if (Availability.NotBusy.TryGetValue(kind, out var statuses) && statuses.Contains(block.Status))
                continue;
            if (region is not null && !InstallAvailability.InRegion(block.Region, region))
                continue;
            if (skill is not null && !HasSkill(block.Skills, skill))
                continue;
            found.Add(block);
        }
        return
        [
            .. found
                .OrderBy(b => b.WorkDate)
                .ThenBy(b => b.Region, StringComparer.Ordinal)
                .ThenBy(b => b.StartsAt)
                .ThenBy(b => b.RefId, StringComparer.Ordinal),
        ];
    }

    // Pass days and demand already filtered. Grouped rolls the per-region rows up to InstallAvailability's areas,
    // summing the underlying counts and hours. secondary is InstallAvailability.LentWindows, keyed like the rows.
    public static List<CalendarEntry> Entries(
        IEnumerable<TechDay> days,
        IEnumerable<Block> demand,
        DateOnly start,
        DateOnly end,
        bool grouped = false,
        InstallAvailability.CalendarLending? secondary = null
    )
    {
        string Key(string region) => grouped ? InstallAvailability.AreaFor(region) : InstallAvailability.CurrentName(region);
        var totals = new Dictionary<DateOnly, Capacity>();
        var regions = new Dictionary<DateOnly, Dictionary<string, Capacity>>();
        Capacity Total(DateOnly date) => totals.TryGetValue(date, out var c) ? c : totals[date] = new Capacity();
        Capacity Region(DateOnly date, string region)
        {
            if (!regions.TryGetValue(date, out var byRegion))
                regions[date] = byRegion = [];
            return byRegion.TryGetValue(region, out var c) ? c : byRegion[region] = new Capacity();
        }

        foreach (var day in days)
        {
            Total(day.WorkDate).AddDay(day);
            Region(day.WorkDate, Key(day.Region)).AddDay(day);
        }
        foreach (var block in demand)
        {
            Total(block.WorkDate).AddDemand(block);
            Region(block.WorkDate, Key(block.Region)).AddDemand(block);
        }
        // A cell with no techs or work that day can still be lent windows, and they would show nowhere without a row.
        foreach (var (key, date) in secondary?.Lent.Keys.ToList() ?? [])
            if (date >= start && date <= end)
                Region(date, key);
        var result = new List<CalendarEntry>();
        for (var current = start; current <= end; current = current.AddDays(1))
        {
            var byRegion = regions.GetValueOrDefault(current, []);
            result.Add(
                new CalendarEntry(
                    current,
                    Total(current).Finish(),
                    [.. byRegion.Keys.Order(StringComparer.Ordinal).Select(name => byRegion[name].Finish().ForRegion(name, secondary?.Lent.GetValueOrDefault((name, current)) ?? 0, secondary?.Given.GetValueOrDefault((name, current)) ?? 0))]
                )
            );
        }
        return result;
    }

    public static List<RegionTotal> RegionTotals(IEnumerable<CalendarEntry> entries)
    {
        var totals = new Dictionary<string, Capacity>();
        foreach (var row in entries.SelectMany(e => e.ByRegion))
        {
            if (!totals.TryGetValue(row.Region, out var total))
                totals[row.Region] = total = new Capacity();
            total.TechsOff += row.TechsOff;
            total.ShiftH += row.ShiftH;
            total.AvailableH += row.AvailableH;
            total.BookedH += row.BookedH;
            total.FreeH += row.FreeH;
            total.BookableSlots += row.BookableSlots;
            total.BookedSlots += row.BookedSlots;
            total.FreeSlots += row.FreeSlots;
            total.Jobs += row.Jobs;
            total.Tickets += row.Tickets;
            total.UnassignedJobs += row.UnassignedJobs;
            total.UnassignedTickets += row.UnassignedTickets;
            total.UnassignedH += row.UnassignedH;
        }
        return
        [
            .. totals.Keys.Order(StringComparer.Ordinal).Select(name =>
            {
                var t = totals[name].Finish();
                return new RegionTotal(
                    name,
                    t.ShiftH,
                    t.AvailableH,
                    t.BookedH,
                    t.FreeH,
                    t.BookableSlots,
                    t.BookedSlots,
                    t.FreeSlots,
                    t.Jobs,
                    t.Tickets,
                    t.UnassignedJobs,
                    t.UnassignedTickets,
                    t.UnassignedH,
                    t.Utilization,
                    t.NetSlots,
                    t.NetH,
                    t.TechsOff
                );
            }),
        ];
    }
}
