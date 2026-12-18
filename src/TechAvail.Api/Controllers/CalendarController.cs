using Microsoft.AspNetCore.Mvc;
using TechAvail.Core;
using TechAvail.Core.Parsing;
using TechAvail.Data;

namespace TechAvail.Api.Controllers;

public sealed class CalendarController(IFeedReads store, ApiSettings settings, TimeProvider clock) : V1Controller(store, settings, clock)
{
    public sealed record Filters(string? Region, string? Skill, string Calendar);

    public sealed record Interval(DateTime Start, DateTime End);

    public sealed record WorkRow(
        string Kind,
        string RefId,
        string Status,
        string TaskType,
        string Skills,
        string Region,
        DateTime StartsAt,
        DateTime EndsAt,
        string? AddressIssue
    )
    {
        public static WorkRow From(Block b) => new(b.Kind, b.RefId, b.Status, b.TaskType, b.Skills, b.Region, b.StartsAt, b.EndsAt, b.AddressIssue);
    }

    public sealed record Free(DateTime OpenFrom, DateTime OpenUntil, int OpenMinutes);

    public sealed record TechDetail(
        string TechId,
        string TechName,
        string Region,
        string Skills,
        double ShiftH,
        double LunchH,
        double TimeOffH,
        double AvailableH,
        double BookedH,
        double FreeH,
        int BookableSlots,
        int FreeSlots,
        int Jobs,
        int Tickets,
        bool OnTimeOff,
        List<Interval> Shifts,
        List<Interval> TimeOff,
        List<WorkRow> Work,
        List<Free> Free
    )
    {
        public static TechDetail From(TechDay d) =>
            new(
                d.TechId,
                d.TechName,
                d.Region,
                d.Skills,
                d.ShiftHours,
                d.LunchHours,
                d.TimeOffHours,
                d.AvailableHours,
                d.BookedHours,
                d.FreeHours,
                d.BookableWindows,
                d.FreeWindows,
                d.Jobs,
                d.Tickets,
                d.OnTimeOff,
                [.. d.Shifts.Select(s => new Interval(s.Start, s.End))],
                [.. d.TimeOff.Select(s => new Interval(s.Start, s.End))],
                [.. d.Work.Select(WorkRow.From)],
                [.. d.Free.Select(s => new Free(s.OpenFrom, s.OpenUntil, s.OpenMinutes))]
            );
    }

    public sealed record RangeResponse(SnapshotInfo? Snapshot, Filters Filters, DateOnly Start, DateOnly End, List<CalendarEntry> Days);

    public sealed record DayResponse(
        SnapshotInfo? Snapshot,
        Filters Filters,
        DateOnly Date,
        Capacity Totals,
        List<RegionCapacity> ByRegion,
        List<TechDetail> Techs,
        List<WorkRow> Unassigned
    );

    internal (List<TechDay> Days, List<Block> Demand, List<CalendarEntry> Entries, HashSet<DateOnly> ClosedDates) CapacityFor(
        List<Block> blocks,
        DateOnly start,
        DateOnly end,
        string? region,
        string? skill,
        string calendar,
        bool grouped = false,
        bool secondary = false
    )
    {
        var found = Availability.TechDays(blocks, LocalNow(), start, end, calendar);
        // Judged on every region's techs, before any filter, so a filtered view reads the same days as the sheet.
        var closed = Availability.ClosedDates(found);
        var days = CapacityRollup.FilterDays(found, region, skill);
        var demand = CapacityRollup.UnassignedWork(blocks, start, end, region, skill, calendar);
        // Secondary regions are the install calendar's policy (docs/business-rules.md#secondary-regions). The lenders are
        // every region's techs, so a region filter picks the rows shown, and a territory filter inside a group trims
        // that area as on the sheet. Any region a shift names can borrow, whatever dates the range covers.
        InstallAvailability.CalendarLending? lent = null;
        if (secondary && calendar == "install")
        {
            var (allDays, allDemand) = region is null
                ? (days, demand)
                : (CapacityRollup.FilterDays(found, null, skill), CapacityRollup.UnassignedWork(blocks, start, end, null, skill, calendar));
            var regions = blocks.Where(b => b.Kind == "shift" && b.Region.Length > 0).Select(b => b.Region).Distinct();
            lent = InstallAvailability.LentWindows(allDays, allDemand, Dates(start, end), grouped, regions, region, closed);
        }
        return (days, demand, CapacityRollup.Entries(days, demand, start, end, grouped, lent), closed);
    }

    static IEnumerable<DateOnly> Dates(DateOnly start, DateOnly end)
    {
        for (var date = start; date <= end; date = date.AddDays(1))
            yield return date;
    }

    [HttpGet("calendar")]
    public RangeResponse Range(DateOnly? start, string? region, string? skill, int days = 30, string calendar = "install", string? regions = null)
    {
        CheckDays(days);
        CheckCalendar(calendar);
        var grouped = Grouped(regions);
        var (blocks, snapshot) = Latest();
        var (from, to) = Window(start, days);
        var (_, _, entries, _) = CapacityFor(blocks, from, to, region, skill, calendar, grouped, secondary: true);
        return new RangeResponse(Info(snapshot), new Filters(region, skill, calendar), from, to, entries);
    }

    [HttpGet("calendar/{day}")]
    public DayResponse Day(DateOnly day, string? region, string? skill, string calendar = "install", string? regions = null)
    {
        CheckCalendar(calendar);
        var grouped = Grouped(regions);
        CheckSpan(day, 1);
        var (blocks, snapshot) = Latest();
        var (days, demand, entries, _) = CapacityFor(blocks, day, day, region, skill, calendar, grouped, secondary: true);
        var entry = entries.Single();
        return new DayResponse(
            Info(snapshot),
            new Filters(region, skill, calendar),
            entry.Date,
            entry.Totals,
            entry.ByRegion,
            [.. days.Select(TechDetail.From)],
            [.. demand.Select(WorkRow.From)]
        );
    }
}
