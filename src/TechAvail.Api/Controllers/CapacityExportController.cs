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
        var (techDays, demand, _) = new CalendarController(Store, Settings, Clock).CapacityFor(blocks, from, from.AddDays(5), region, skill, calendar);
        var dates = Availability.ExportDates(from, techDays);
        var to = dates[^1];
        // The install grid keeps every region's techs and work, since a tech in another area can lend windows to the
        // filtered one; the grid shows only the filtered area.
        var install = calendar == "install" ? WholeInstallGrid(blocks, from, region, skill, dates) : null;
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
            WindowSummary.Build(techDays, demand, dates, LocalNow(), calendar),
            [.. demand.Where(b => dates.Contains(b.WorkDate)).DistinctBy(b => (b.Kind, b.RefId, b.StartsAt, b.EndsAt))],
            install
        );
        return Workbook(data, $"capacity_{Today():yyyy-MM-dd}.xlsx");
    }

    InstallGrid WholeInstallGrid(List<Block> blocks, DateOnly from, string? region, string? skill, List<DateOnly> dates)
    {
        var (techDays, demand, _) = new CalendarController(Store, Settings, Clock).CapacityFor(blocks, from, from.AddDays(5), null, skill, "install");
        return InstallAvailability.Build(techDays, demand, dates, Today(), region);
    }
}
