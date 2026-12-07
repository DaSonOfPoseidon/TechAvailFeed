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
        // Five business days span at most six dates: one Sunday.
        CheckSpan(from, 6);
        var calendars = new CalendarController(Store, Settings, Clock);
        var (techDays, demand, _) = calendars.CapacityFor(blocks, from, from.AddDays(5), region, skill, calendar);
        var dates = Availability.ExportDates(from, techDays);
        var to = dates[^1];
        // The install grid and the Summary keep every region's techs and work, since a tech in another area can lend
        // windows to the filtered one; they show only the filtered area.
        var (allDays, allDemand) = (techDays, demand);
        if (region is not null)
        {
            var whole = calendars.CapacityFor(blocks, from, from.AddDays(5), null, skill, calendar);
            (allDays, allDemand) = (whole.Days, whole.Demand);
        }
        var install = calendar == "install" ? InstallAvailability.Build(allDays, allDemand, dates, Today(), region) : null;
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
            WindowSummary.Build(allDays, allDemand, dates, LocalNow(), calendar, region),
            [.. demand.Where(b => dates.Contains(b.WorkDate)).DistinctBy(b => (b.Kind, b.RefId, b.StartsAt, b.EndsAt))],
            install
        );
        return Workbook(data, $"capacity_{Today():yyyy-MM-dd}.xlsx");
    }
}
