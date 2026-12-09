using Microsoft.AspNetCore.Mvc;
using TechAvail.Data;

namespace TechAvail.Api.Controllers;

public sealed class KpisController(IFeedReads store, ApiSettings settings, TimeProvider clock) : V1Controller(store, settings, clock)
{
    public sealed record CapacityResponse(
        SnapshotInfo? Snapshot,
        CalendarController.Filters Filters,
        List<DatedCapacity> Series,
        List<RegionTotal> ByRegion
    );

    [HttpGet("kpis/capacity")]
    public CapacityResponse Capacity(DateOnly? start, string? region, string? skill, int days = 30, string calendar = "install", string? regions = null)
    {
        CheckDays(days);
        CheckCalendar(calendar);
        var grouped = Grouped(regions);
        var (blocks, snapshot) = Latest();
        var (from, to) = Window(start, days);
        var calendarController = new CalendarController(Store, Settings, Clock);
        var (_, _, entries) = calendarController.CapacityFor(blocks, from, to, region, skill, calendar, grouped);
        return new CapacityResponse(
            Info(snapshot),
            new CalendarController.Filters(region, skill, calendar),
            [
                .. entries
                    .Where(e => Kpis.Charted(e.Date, e.Totals is { BookableSlots: 0, BookedSlots: 0, UnassignedJobs: 0, UnassignedTickets: 0 }))
                    .Select(e => e.Totals.ForDate(e.Date)),
            ],
            CapacityRollup.RegionTotals(entries)
        );
    }

    public sealed record OutcomeFilters(string? Region, string? Tech);

    public sealed record OutcomesResponse(
        SnapshotInfo? Snapshot,
        OutcomeFilters Filters,
        DateOnly Start,
        DateOnly End,
        List<DayKpis> Days,
        ByKind Totals,
        List<RegionKpis> ByRegion,
        List<TechKpis> ByTech,
        List<TechOption> Techs
    );

    [HttpGet("kpis/outcomes")]
    public OutcomesResponse Outcomes(DateOnly? start, DateOnly? end, string? region, string? tech, string? regions = null)
    {
        var grouped = Grouped(regions);
        var (from, to) = HistoryWindow(start, end);
        var kpis = Kpis.OutcomeKpis(new OutcomeHistory(Store, Settings.Tz, Clock).Range(from, to), region, tech, grouped);
        return new OutcomesResponse(
            Info(Store.SnapshotMeta()),
            new OutcomeFilters(region, tech),
            from,
            to,
            [.. kpis.Days.Where(Kpis.Charted)],
            kpis.Totals,
            kpis.ByRegion,
            kpis.ByTech,
            kpis.Techs
        );
    }
}
