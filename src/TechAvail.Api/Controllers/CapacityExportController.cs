using Microsoft.AspNetCore.Mvc;
using TechAvail.Core;
using TechAvail.Core.Parsing;
using TechAvail.Data;

namespace TechAvail.Api.Controllers;

public sealed class CapacityExportController(IFeedReads store, ApiSettings settings, TimeProvider clock) : V1Controller(store, settings, clock)
{
    [HttpGet("capacity.xlsx")]
    [Produces(Xlsx.ContentType)]
    public IActionResult Get(DateOnly? start, string? region, string? skill, string calendar = "install")
    {
        CheckCalendar(calendar);
        var (blocks, snapshot) = Latest();
        var from = start ?? Today();
        CheckSpan(from, Availability.ExportDays);
        var calendars = new CalendarController(Store, Settings, Clock);
        // The install grid and the Summary keep every region's techs and work, since a tech in another area can lend
        // windows to the filtered one; they show only the filtered area. The dates come from those techs too, so a
        // filtered sheet keeps the Sunday the unfiltered one does.
        var (allDays, allDemand, _, closed) = calendars.CapacityFor(blocks, from, from.AddDays(Availability.ExportDays - 1), null, skill, calendar);
        var demand = region is null ? allDemand : calendars.CapacityFor(blocks, from, from.AddDays(Availability.ExportDays - 1), region, skill, calendar).Demand;
        var dates = Availability.ExportDates(from, allDays);
        var to = dates[^1];
        var install = calendar == "install" ? InstallAvailability.Build(allDays, allDemand, dates, Today(), region, closed) : null;
        var data = CapacityExport.Workbook(
            Settings.Tz,
            Clock.GetUtcNow(),
            snapshot.Id,
            snapshot.GeneratedAt,
            new()
            {
                ["calendar"] = calendar,
                ["region"] = region,
                ["skill"] = skill,
                ["from"] = from,
                ["to"] = to,
            },
            WindowSummary.Build(allDays, allDemand, dates, LocalNow(), calendar, region, closed),
            [.. demand.Where(b => dates.Contains(b.WorkDate)).DistinctBy(b => (b.Kind, b.RefId, b.StartsAt, b.EndsAt))],
            install,
            from
        );
        return Workbook(data, $"capacity_{Today():yyyy-MM-dd}.xlsx");
    }
}
