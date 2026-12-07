using System.Globalization;
using ClosedXML.Excel;
using TechAvail.Core;
using TechAvail.Core.Parsing;
using Column = TechAvail.Api.Xlsx.Column;

namespace TechAvail.Api;

public static class CapacityExport
{
    public const string InstallSheet = "Install availability";
    public const string Full = "FULL";
    public const string CoveredFull = "FULL*";

    const double MaxRowHeight = 409;

    public static readonly IReadOnlyDictionary<string, (string Fill, string Font)> StatusColors = new Dictionary<string, (string, string)>
    {
        [InstallAvailability.Open] = Xlsx.Good,
        [InstallAvailability.Limited] = Xlsx.Neutral,
        [InstallAvailability.Full] = Xlsx.Bad,
        [InstallAvailability.NoTechs] = Xlsx.Bad,
        [InstallAvailability.Closed] = Xlsx.Muted,
    };

    static readonly (string Status, string Meaning)[] Legend =
    [
        (InstallAvailability.Open, $"{InstallAvailability.LimitedBelow:0%} or more of booking windows free"),
        (InstallAvailability.Limited, $"Under {InstallAvailability.LimitedBelow:0%} free"),
        (InstallAvailability.Full, "Shows 0% free: no booking windows left, or under half a percent"),
        (InstallAvailability.NoTechs, "The area's techs are all on time off (PTO)"),
        (InstallAvailability.Closed, "No techs scheduled, or not a booking day (Sunday)"),
    ];

    public static string AvailabilityNote(InstallGrid grid) =>
        $"Availability: the share of an area's 2-hour booking windows {(grid.WindowStarts.Count > 0 ? $"({InstallAvailability.WindowList(grid.WindowStarts)}) " : "")}"
        + "that its working techs still have free to book minus unassigned jobs and tickets."
        + (
            grid.Rows.SelectMany(r => r.Days.Append(r.Total)).Any(Starred)
                ? " * marks an area that counts booking windows lent by techs of other areas, or one kept off Full because such a tech still has a window free."
                : ""
        );

    static bool Starred(AvailabilityCell cell) => cell.Borrowed > 0 || cell.SecondaryCover;

    internal static readonly (string Name, object? Text)[] Definitions =
    [
        (
            "Availability",
            "Install availability sheet: free booking windows / bookable windows (windows wholly inside a tech's "
                + "shift, minus lunch and time off, booked or not), per VP area. Today's only count if they start at "
                + "least 30 minutes after the export. Each unassigned job or ticket takes the free windows it is scheduled in "
                + "from one tech in its area, so a window it fills isn't counted as free. A window lent to another area "
                + "(see *) moves from the lending area's free and bookable counts to the borrowing area's."
        ),
        (
            "Status",
            $"Open: {InstallAvailability.LimitedBelow:0%} or more, as shown (whole percent). Limited: under "
                + $"{InstallAvailability.LimitedBelow:0%}. Full: shows 0% (under half a percent free, or nothing left) and no tech who lists the area as a secondary region has a window free (see *). No Techs: the area's "
                + "techs are all on time off. Closed: no tech scheduled, or no booking windows that day (Sunday)."
        ),
        (
            "*",
            "Install availability sheet: a starred cell includes booking windows lent by techs whose secondary region is "
                + "this area. Windows are lent only when this area reads Full (0%), No Techs or Closed with no techs scheduled, "
                + "and only from techs whose own area stays Open (30% or more) after the window goes. A star also marks a cell "
                + "that shows 0% but reads Limited, not Full: a tech from another area who lists it as a secondary region "
                + "still has a window free, and it isn't counted in the percent."
        ),
        (
            "Techs Available",
            "Summary sheet: techs with at least an hour free in the window, plus secondary techs, minus the unassigned "
                + "jobs and tickets that fall in it. FULL when nothing is left (red), unless a tech who lists the area as a "
                + "secondary region is still free in the window: then FULL* (amber). Today's windows count from 30 minutes "
                + "after the export."
        ),
        (
            "Secondary",
            "Summary sheet: techs lent between areas in the window. A row with no techs left over borrows free techs "
                + "from other areas that list it as a secondary region (+), as long as the lender's own row keeps a tech "
                + "free after the loan; a lending row shows the loss (-). It is already in Techs Available."
        ),
        ("MDU Available", "A tech with the MDU skill has a free hour starting in the window (No when FULL)."),
        .. InstallAvailability.Areas.Select(a => ($"  {a.Area}", (object?)string.Join(", ", a.Territories))),
        ("  Other territories", "Rows of their own, listed when they have install techs in the sheet's days."),
    ];

    static readonly Column[] SummaryColumns =
    [
        new("Date", Xlsx.Date, 12),
        new("Area"),
        new("Timeframe"),
        new("Secondary"),
        new("Techs Available"),
        new("MDU Available"),
    ];

    static object?[] SummaryRow(WindowRow r) =>
        [
            r.Date,
            r.Area,
            r.Window.ToString("h tt", CultureInfo.InvariantCulture),
            r.Secondary - r.Lent is not 0 and var moved ? moved : null,
            r.Net > 0 ? r.Net : r.SecondaryCover ? CoveredFull : Full,
            r.Net > 0 && r.Mdu ? "Yes" : "No",
        ];

    static readonly Column[] BlockColumns =
    [
        new("Date", Xlsx.Date, 12),
        new("Kind"),
        new("Ref"),
        new("Status"),
        new("Task type"),
        new("Tech id"),
        new("Tech"),
        new("Region"),
        new("Starts", Xlsx.Time, 17),
        new("Ends", Xlsx.Time, 17),
        new("Address issue"),
    ];

    static object?[] BlockRow(Block b) =>
        [b.WorkDate, b.Kind, b.RefId, b.Status, b.TaskType, b.TechId, b.TechName, b.Region, b.StartsAt, b.EndsAt, b.AddressIssue];

    static void WriteSheets(XLWorkbook wb, List<WindowRow> windows, List<Block> demand)
    {
        var summary = Xlsx.WriteSheet(wb, "Summary", SummaryColumns, [.. windows.Select(SummaryRow)], stripes: false);
        Xlsx.Highlight(
            summary,
            windows.Count,
            SummaryColumns.Length,
            5,
            [(Full, Xlsx.Bad.Fill, Xlsx.Bad.Font), (CoveredFull, Xlsx.Neutral.Fill, Xlsx.Neutral.Font)]
        );
        Xlsx.WriteSheet(wb, "Unassigned work", BlockColumns, [.. demand.Select(BlockRow)]);
    }

    // Laid out to paste into an email as one block; the exceptions text sits in one wrapped cell so it
    // pastes as plain lines.
    static void WriteInstall(XLWorkbook wb, InstallGrid grid)
    {
        var ws = wb.Worksheets.Add(InstallSheet);
        ws.Cell(1, 1).Value = InstallAvailability.Title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;

        var columns = grid.Days.Count + 2;
        var text = ws.Range(3, 1, 3, columns).Merge();
        text.FirstCell().Value = string.Join("\n", grid.Exceptions);
        text.Style.Alignment.WrapText = true;
        text.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        // Excel caps a row at 409 points; a longer list stays whole in the cell (and pastes whole).
        ws.Row(3).Height = Math.Min(15 * grid.Exceptions.Count, MaxRowHeight);

        var row = 5;
        var header = row;
        Xlsx.HeaderRow(
            ws,
            row,
            [
                "Area",
                .. grid.Days.Select(d => d.ToString("ddd M/d", CultureInfo.InvariantCulture)),
                $"{grid.Days.Count}-Day Total",
            ]
        );
        foreach (var area in grid.Rows)
        {
            ws.Cell(++row, 1).Value = area.Area;
            var column = 1;
            foreach (var cell in area.Days.Append(area.Total))
            {
                var target = ws.Cell(row, ++column);
                var starred = Starred(cell);
                if (cell.Share is { } share)
                {
                    target.Value = share;
                    target.Style.NumberFormat.Format = starred ? "0%\"*\"" : "0%";
                }
                else
                    target.Value = starred ? $"{cell.Status}*" : cell.Status;
                target.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                Xlsx.Fill(target, StatusColors[cell.Status]);
            }
        }
        Xlsx.Borders(ws, header, row, columns);

        ws.Cell(++row, 1).Value = "Legend";
        ws.Cell(row, 1).Style.Font.Bold = true;
        foreach (var (status, meaning) in Legend)
        {
            ws.Cell(++row, 1).Value = status;
            Xlsx.Fill(ws.Cell(row, 1), StatusColors[status]);
            ws.Cell(row, 2).Value = meaning;
        }
        ws.Cell(++row, 1).Value = AvailabilityNote(grid);

        Xlsx.SetWidth(ws.Column(1), 28);
        for (var c = 2; c <= columns; c++)
            Xlsx.SetWidth(ws.Column(c), 12);
    }

    public static byte[] Workbook(
        TimeZoneInfo tz,
        DateTimeOffset now,
        long snapshotId,
        DateTimeOffset? generatedAt,
        OrderedDictionary<string, object?> filters,
        List<WindowRow> windows,
        List<Block> demand,
        InstallGrid? install = null
    )
    {
        using var wb = new XLWorkbook();
        if (install is not null)
            WriteInstall(wb, install);
        WriteSheets(wb, windows, demand);
        new AboutSheet(wb)
            .ExportedAt(tz, now)
            .Add("Snapshot id", snapshotId)
            .Add("Snapshot generated at", generatedAt is { } g ? TimeZoneInfo.ConvertTime(g, tz).DateTime : null)
            .Filters(filters)
            .Section("Metric", "Definition", Definitions);
        return Xlsx.Save(wb);
    }
}
