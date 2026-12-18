using System.Net;
using ClosedXML.Excel;
using TechAvail.Core;
using TechAvail.Core.Parsing;
using TechAvail.Data;
using TechAvail.Data.Tests;

namespace TechAvail.Api.Tests;

public class CapacityExportTests
{
    static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    static readonly DateTimeOffset Now = new(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

    static XLWorkbook Open(byte[] data) => new(new MemoryStream(data));

    static Dictionary<string, XLCellValue> About(XLWorkbook wb) =>
        wb.Worksheet("About").RowsUsed().Where(r => !r.Cell(1).IsEmpty()).ToDictionary(r => r.Cell(1).GetString(), r => r.Cell(2).Value);

    internal static Block B(string kind, string start, string end, string tech = "a", string region = "", string skills = "", string reference = "") =>
        new()
        {
            Kind = kind,
            WorkDate = new DateOnly(2026, 10, 6),
            TechId = tech,
            TechName = tech.ToUpperInvariant(),
            StartsAt = new DateOnly(2026, 10, 6).ToDateTime(TimeOnly.Parse(start)),
            EndsAt = new DateOnly(2026, 10, 6).ToDateTime(TimeOnly.Parse(end)),
            RefId = reference,
            Status = "A",
            Department = "FIELD",
            Region = region,
            Skills = skills,
            TaskType = kind == "job" ? "3" : "",
        };

    internal static void Seed(TestDatabase db)
    {
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        feed.Blocks.AddRange(
            [
                B("shift", "08:00", "17:00", "a", "North", "INS, RECO"),
                B("shift", "08:00", "17:00", "b", "South", "INS"),
                B("job", "08:00", "10:00", "a", reference: "j1"),
                B("job_unassigned", "09:00", "11:00", "", "North", reference: "u1"),
            ]
        );
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
    }

    [Fact]
    public void Empty_workbook_still_opens_with_headers_and_definitions()
    {
        using var wb = Open(CapacityExport.Workbook(Chicago, Now, 1, null, new() { ["region"] = "North" }, [], []));
        Assert.Equal(["Summary", "Unassigned work", "About"], wb.Worksheets.Select(ws => ws.Name));
        Assert.Equal(1, wb.Worksheet("Summary").LastRowUsed()!.RowNumber());
        var about = About(wb);
        Assert.Equal("North", about["Filter: region"].GetText());
        Assert.True(about.ContainsKey("Techs Available"));
        Assert.False(about.ContainsKey("Net h"));
    }

    static readonly DateTime Eight = new(2026, 10, 6, 8, 0, 0);
    static readonly DateOnly Tuesday = new(2026, 10, 6);

    [Fact]
    public void The_summary_shows_secondary_techs_and_reads_full_red()
    {
        List<WindowRow> rows =
        [
            new(Tuesday, "Albany", Eight, 0, 0, false, Secondary: 1),
            new(Tuesday, "Carrollton", Eight, 3, 0, false, Lent: 1),
            new(Tuesday, "Marshall", Eight, 0, 1, false),
            new(Tuesday, "Xenia", Eight, 0, 1, false),
            new(Tuesday, "Zed", Eight, 1, 0, false),
        ];
        using var wb = Open(CapacityExport.Workbook(Chicago, Now, 1, null, [], rows, []));
        var summary = wb.Worksheet("Summary");
        Assert.Equal(
            [("Albany", 1.0, 1.0), ("Carrollton", -1.0, 2.0), ("Marshall", 0.0, 0.0), ("Xenia", 0.0, 0.0), ("Zed", 0.0, 1.0)],
            Enumerable
                .Range(2, 5)
                .Select(r =>
                    (
                        summary.Cell(r, 2).GetText(),
                        summary.Cell(r, 4).IsEmpty() ? 0 : summary.Cell(r, 4).GetDouble(),
                        summary.Cell(r, 5).Value.IsNumber ? summary.Cell(r, 5).GetDouble() : 0.0
                    )
                )
        );
        Assert.Equal(["FULL", "FULL"], [summary.Cell(4, 5).GetText(), summary.Cell(5, 5).GetText()]);
        static int Argb(string html) => XLColor.FromHtml(html).Color.ToArgb();
        Assert.Equal(
            [("$E2=\"FULL\"", Argb(Xlsx.Bad.Fill), Argb(Xlsx.Bad.Font))],
            summary.ConditionalFormats.Select(r =>
                (r.Values[1].Value.TrimStart('='), r.Style.Fill.BackgroundColor.Color.ToArgb(), r.Style.Font.FontColor.Color.ToArgb())
            )
        );
        Assert.Contains("Secondary", About(wb).Keys);
    }

    [DbFact]
    public async Task Capacity_is_a_workbook()
    {
        using var db = new TestDatabase();
        Seed(db);
        using var factory = new ApiFactory(db, Now);
        var response = await factory.CreateClient().GetAsync("/api/v1/capacity.xlsx");
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("attachment; filename=\"capacity_2026-10-06.xlsx\"", response.Content.Headers.GetValues("Content-Disposition").Single());
        using var wb = Open(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal([CapacityExport.InstallSheet, "Summary", "Unassigned work", "About"], wb.Worksheets.Select(ws => ws.Name));
        var summary = wb.Worksheet("Summary");
        Assert.Equal(
            ["Date", "Area", "Timeframe", "Secondary", "Techs Available", "MDU Available"],
            summary.Row(1).CellsUsed().Select(c => c.GetString())
        );
        // North's 8 AM: a's job fills it and u1 needs a tech too. South's b is free all morning.
        Assert.Equal(
            (new DateTime(2026, 10, 6), "North", "8 AM", "FULL", "No"),
            (summary.Cell(2, 1).GetDateTime(), summary.Cell(2, 2).GetText(), summary.Cell(2, 3).GetText(), summary.Cell(2, 5).GetText(), summary.Cell(2, 6).GetText())
        );
        var south = summary.RowsUsed().First(r => r.Cell(2).GetString() == "South");
        Assert.Equal(("8 AM", 1.0), (south.Cell(3).GetText(), south.Cell(5).GetDouble()));
        Assert.False(summary.Tables.Single().ShowRowStripes);
        Assert.Equal(new DateTime(2026, 10, 26), About(wb)["Filter: to"].GetDateTime());
        Assert.Equal("u1", wb.Worksheet("Unassigned work").Cell(2, 3).GetText());
        var headers = wb.Worksheets.SelectMany(ws => ws.Row(1).CellsUsed()).Select(c => c.GetString()).ToHashSet();
        Assert.DoesNotContain(headers, h => h.Contains("lat", StringComparison.OrdinalIgnoreCase) || h.Contains("lon", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Address issue", headers);
    }

    [Fact]
    public void Install_availability_is_the_first_sheet_laid_out_for_the_email()
    {
        static TechDay Day(int date, string region, int free, int bookable) =>
            new(new DateOnly(2026, 10, date), "t", "T", region, "INS", [], [], [], [], 0, 0, 0, 0, 0, 0, 0, 0, false, free, bookable);

        var start = new DateOnly(2026, 10, 16);
        var grid = InstallAvailability.Build(
            [Day(16, "Carrollton", 1, 10), Day(16, "Columbia Core", 2, 10), Day(17, "Columbia Core", 5, 10)],
            [],
            [.. Enumerable.Range(0, Availability.ExportDays).Select(start.AddDays)],
            start
        );
        using var wb = Open(CapacityExport.Workbook(Chicago, Now, 1, null, [], [], [], grid));
        Assert.Equal(CapacityExport.InstallSheet, wb.Worksheets.First().Name);
        var ws = wb.Worksheet(CapacityExport.InstallSheet);
        Assert.Equal(InstallAvailability.Title, ws.Cell(1, 1).GetText());
        // No As-of row (the About sheet has the export time); the exceptions are one wrapped cell.
        Assert.True(ws.Row(2).IsEmpty());
        var text = ws.Cell(3, 1);
        Assert.True(text.IsMerged() && text.Style.Alignment.WrapText);
        Assert.Equal(string.Join("\n", grid.Exceptions), text.GetText());
        // Carrollton has no techs scheduled on Saturday; 10% on Friday is Limited, not an exception.
        Assert.Contains("Carrollton - Closed", grid.Exceptions);
        Assert.DoesNotContain("Carrollton - Limited", grid.Exceptions);

        var headers = ws.Column(1).CellsUsed().Where(c => c.GetString() == "Area").Select(c => c.Address.RowNumber).ToList();
        Assert.Equal(3, headers.Count);
        Assert.Equal(
            ["Week 1: Fri 10/16 - Thu 10/22", "Week 2: Fri 10/23 - Thu 10/29", "Week 3: Fri 10/30 - Thu 11/5"],
            headers.Select(h => ws.Cell(h - 1, 1).GetText())
        );
        Assert.All(headers, h => Assert.True(ws.Cell(h - 1, 1).Style.Font.Bold));
        Assert.Equal(
            ["Area", "Fri 10/16", "Sat 10/17", "Sun 10/18", "Mon 10/19", "Tue 10/20", "Wed 10/21", "Thu 10/22", "7-Day Total"],
            ws.Row(headers[0]).CellsUsed().Select(c => c.GetString())
        );
        Assert.Equal("Fri 10/23", ws.Cell(headers[1], 2).GetText());
        Assert.Equal("Fri 10/30", ws.Cell(headers[2], 2).GetText());
        Assert.Equal(headers[0] + grid.Rows.Count + 3, headers[1]);
        Assert.True(ws.Row(headers[0] + grid.Rows.Count + 1).IsEmpty());
        Assert.All(headers, h => Assert.Equal(["Carrollton", "Central MO"], Enumerable.Range(1, 2).Select(i => ws.Cell(h + i, 1).GetText())));

        var header = headers[0];
        var central = ws.Row(header + 2);
        Assert.Equal(0.2, central.Cell(2).GetDouble());
        Assert.Equal(XLColor.FromHtml(CapacityExport.StatusColors[InstallAvailability.Limited].Fill), central.Cell(2).Style.Fill.BackgroundColor);
        Assert.Equal(XLColor.FromHtml(CapacityExport.StatusColors[InstallAvailability.Open].Fill), central.Cell(3).Style.Fill.BackgroundColor);
        Assert.Equal(InstallAvailability.Closed, central.Cell(4).GetText());
        Assert.Equal(InstallAvailability.Closed, ws.Row(header + 1).Cell(3).GetText());
        // The week total covers that week only: 7 of 20 windows in week 1, nothing in week 2.
        Assert.Equal(0.35, central.Cell(9).GetDouble());
        Assert.Equal(InstallAvailability.Closed, ws.Cell(headers[1] + 2, 9).GetText());

        // The legend follows the last table directly, so the two copy as one block; it and the note appear once.
        var last = headers[^1] + grid.Rows.Count;
        Assert.Equal("Legend", ws.Cell(last + 1, 1).GetText());
        Assert.Single(ws.Column(1).CellsUsed(), c => c.GetString() == "Legend");
        Assert.Equal(
            [InstallAvailability.Open, InstallAvailability.Limited, InstallAvailability.Full, InstallAvailability.NoTechs, InstallAvailability.Closed],
            Enumerable.Range(last + 2, 5).Select(r => ws.Cell(r, 1).GetText())
        );
        Assert.Equal(CapacityExport.AvailabilityNote(grid), ws.Cell(last + 7, 1).GetText());
        Assert.DoesNotContain("About", CapacityExport.AvailabilityNote(grid));
    }

    [Fact]
    public void The_availability_note_lists_the_windows_the_grid_offers()
    {
        static Block Shift(string end) => B("shift", "08:00", end, "a", "Carrollton", "INS");
        var day = new DateOnly(2026, 10, 6);
        var now = new DateTime(2026, 10, 6, 6, 0, 0);

        string Note(string shiftEnd)
        {
            var grid = InstallAvailability.Build(Availability.TechDays([Shift(shiftEnd)], now), [], [day], day);
            using var wb = Open(CapacityExport.Workbook(Chicago, Now, 1, null, [], [], [], grid));
            var ws = wb.Worksheet(CapacityExport.InstallSheet);
            return ws.Cell(ws.Column(1).LastCellUsed()!.Address.RowNumber, 1).GetText();
        }

        Assert.Equal(
            "Availability: the share of an area's 2-hour booking windows (8-10, 10-12, 1-3 and 3-5) that its working techs still have free to book minus unassigned work.",
            Note("17:00")
        );
        Assert.Contains("(8-10, 10-12, 1-3, 3-5 and 5-7)", Note("19:00"));
        Assert.Equal(
            "Availability: the share of an area's 2-hour booking windows that its working techs still have free to book minus unassigned work.",
            CapacityExport.AvailabilityNote(InstallAvailability.Build([], [], [day], day))
        );
    }

    [Fact]
    public void Borrowed_cells_carry_no_star_and_read_their_own_percent()
    {
        static TechDay Tech(string region, string id, int bookable, int[] freeHours, params string[] secondary) =>
            new(new DateOnly(2026, 10, 16), id, id, region, "INS", [], [], [], [], 0, 0, 0, 8, 0, 0, 0, 0, false, freeHours.Length, bookable)
            {
                FreeWindowStarts = [.. freeHours.Select(h => new DateTime(2026, 10, 16, h, 0, 0))],
                SecondaryRegions = secondary,
            };

        // Carrollton borrows 2 windows from Marshall; Albany gets none, since Xenia's home (1/10) is Limited.
        var grid = InstallAvailability.Build(
            [
                Tech("Albany", "a1", 4, []),
                Tech("Carrollton", "c1", 4, []),
                Tech("Marshall", "m1", 10, [8, 10, 13, 15, 17], "Carrollton"),
                Tech("Xenia", "x1", 10, [8], "Albany"),
                Tech("Zed", "z1", 4, []),
            ],
            [],
            [new DateOnly(2026, 10, 16)],
            new DateOnly(2026, 10, 16)
        );
        using var wb = Open(CapacityExport.Workbook(Chicago, Now, 1, null, [], [], [], grid));
        var ws = wb.Worksheet(CapacityExport.InstallSheet);
        IXLCell Cell(string area, int column) => ws.Column(1).CellsUsed().Single(c => c.GetString() == area).WorksheetRow().Cell(column);
        foreach (var area in new[] { "Albany", "Carrollton", "Marshall", "Xenia", "Zed" })
            Assert.All(new[] { 2, 3 }, column => Assert.Equal("0%", Cell(area, column).Style.NumberFormat.Format));
        Assert.Equal(2.0 / 6, Cell("Carrollton", 2).GetDouble(), 6);
        static int Argb(string html) => XLColor.FromHtml(html).Color.ToArgb();
        Assert.Equal((0.0, Argb(Xlsx.Bad.Fill)), (Cell("Albany", 2).GetDouble(), Cell("Albany", 2).Style.Fill.BackgroundColor.Color.ToArgb()));
        Assert.DoesNotContain("*", About(wb).Keys);
        Assert.DoesNotContain("*", CapacityExport.AvailabilityNote(grid));
    }

    [Fact]
    public void A_long_exceptions_list_stays_within_excels_row_height()
    {
        // Every area plus extra territories unavailable on both days: more lines than a row can show.
        List<TechDay> days =
        [
            .. Enumerable.Range(0, 30).Select(i => new TechDay(new DateOnly(2026, 10, 16), $"t{i}", "T", $"Territory {i}", "INS", [], [], [], [], 0, 0, 0, 0, 0, 0, 0, 0, true, 0, 0)),
        ];
        var grid = InstallAvailability.Build(days, [], [new DateOnly(2026, 10, 16), new DateOnly(2026, 10, 17)], new DateOnly(2026, 10, 16));
        Assert.True(grid.Exceptions.Count * 15 > 409);
        using var wb = Open(CapacityExport.Workbook(Chicago, Now, 1, null, [], [], [], grid));
        var ws = wb.Worksheet(CapacityExport.InstallSheet);
        Assert.Equal(string.Join("\n", grid.Exceptions), ws.Cell(3, 1).GetText());
        Assert.True(ws.Row(3).Height <= 409);
    }

    [DbFact]
    public async Task Unassigned_work_is_listed_once_and_not_for_a_skipped_sunday()
    {
        using var db = new TestDatabase();
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        static Block On(DateOnly day, string reference) =>
            B("job_unassigned", "09:00", "11:00", "", "North", reference: reference) with
            {
                WorkDate = day,
                StartsAt = day.ToDateTime(new TimeOnly(9, 0)),
                EndsAt = day.ToDateTime(new TimeOnly(11, 0)),
            };
        // From Saturday 10/10, the window is 10/10 and 10/12-10/15: nobody works Sunday 10/11.
        // "sat" is sent twice; it is one piece of work.
        feed.Blocks.AddRange([On(new DateOnly(2026, 10, 10), "sat"), On(new DateOnly(2026, 10, 10), "sat"), On(new DateOnly(2026, 10, 11), "sun")]);
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
        using var factory = new ApiFactory(db, Now);
        var response = await factory.CreateClient().GetAsync("/api/v1/capacity.xlsx?start=2026-10-10");
        using var wb = Open(await response.Content.ReadAsByteArrayAsync());
        var refs = wb.Worksheet("Unassigned work").Column(3).CellsUsed().Skip(1).Select(c => c.GetString()).ToList();
        Assert.Equal(["sat"], refs);
    }

    // North's share of free install windows on 10/6: tech a is free in 10-12, 1-3 and 3-5 (8-10 has a job), 3 of 4.
    static async Task<double> NorthShare(params Block[] unassigned)
    {
        using var db = new TestDatabase();
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        feed.Blocks.AddRange([B("shift", "08:00", "17:00", "a", "North", "INS"), B("job", "08:00", "10:00", "a", reference: "j1"), .. unassigned]);
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
        using var factory = new ApiFactory(db, Now);
        var response = await factory.CreateClient().GetAsync("/api/v1/capacity.xlsx");
        using var wb = Open(await response.Content.ReadAsByteArrayAsync());
        var sheet = wb.Worksheet(CapacityExport.InstallSheet);
        return sheet.Column(1).CellsUsed().First(c => c.GetString() == "North").WorksheetRow().Cell(2).GetDouble();
    }

    [DbFact]
    public async Task An_unassigned_job_lowers_the_availability_grid()
    {
        Assert.Equal(0.75, await NorthShare());
        // u1 is scheduled 9-11: the 8-10 window is a's job already, so it takes the 10-12 window.
        Assert.Equal(0.5, await NorthShare(B("job_unassigned", "09:00", "11:00", "", "North", reference: "u1")));
        Assert.Equal(0.5, await NorthShare(B("ticket_unassigned", "13:00", "14:00", "", "North", reference: "t1")));
    }

    [DbFact]
    public async Task Unnecessary_jobs_and_closed_tickets_do_not_lower_the_availability_grid()
    {
        Assert.Equal(
            0.75,
            await NorthShare(
                B("job_unassigned", "13:00", "14:00", "", "North", reference: "u1") with { Status = "U" },
                B("job_unassigned", "13:00", "14:00", "", "North", reference: "u2") with { Status = "X" },
                B("ticket_unassigned", "13:00", "14:00", "", "North", reference: "t1") with { Status = "C" }
            )
        );
    }

    [DbFact]
    public async Task Another_regions_unassigned_work_leaves_the_grid_alone() =>
        Assert.Equal(0.75, await NorthShare(B("job_unassigned", "13:00", "14:00", "", "South", reference: "u1")));

    // An area filter takes the techs of every territory in it, so the grid and Summary fill instead of reading Closed.
    [DbFact]
    public async Task An_area_filter_fills_the_workbook()
    {
        using var db = new TestDatabase();
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        feed.Blocks.AddRange(
            [
                B("shift", "08:00", "17:00", "a", "Columbia Core", "INS"),
                B("shift", "08:00", "17:00", "b", "Jefferson City Area", "INS"),
                B("shift", "08:00", "17:00", "c", "St Louis West", "INS"),
                B("job", "08:00", "10:00", "a", reference: "j1"),
            ]
        );
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
        using var factory = new ApiFactory(db, Now);
        var client = factory.CreateClient();

        using var central = Open(await (await client.GetAsync("/api/v1/capacity.xlsx?region=Central MO")).Content.ReadAsByteArrayAsync());
        var grid = central.Worksheet(CapacityExport.InstallSheet);
        var row = grid.Column(1).CellsUsed().First(c => c.GetString() == "Central MO").WorksheetRow();
        // a has 3 of 4 windows free (8-10 is a job), b all 4.
        Assert.Equal(7.0 / 8, row.Cell(2).GetDouble());
        Assert.DoesNotContain(grid.Column(1).CellsUsed(), c => c.GetString() == "STL Area");

        using var one = Open(await (await client.GetAsync("/api/v1/capacity.xlsx?region=Columbia Core")).Content.ReadAsByteArrayAsync());
        var oneRow = one.Worksheet(CapacityExport.InstallSheet).Column(1).CellsUsed().First(c => c.GetString() == "Central MO").WorksheetRow();
        Assert.Equal(3.0 / 4, oneRow.Cell(2).GetDouble());
    }

    // The filter picks the area shown; the techs lending to it come from other areas.
    [DbFact]
    public async Task A_region_filter_still_borrows_windows_from_other_areas()
    {
        using var db = new TestDatabase();
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        // North's one tech is booked solid (0 of 4 windows free); South's is all free and lists North.
        feed.Blocks.AddRange(
            [
                B("shift", "08:00", "17:00", "a", "North", "INS"),
                B("job", "08:00", "12:00", "a", reference: "j1"),
                B("job", "13:00", "17:00", "a", reference: "j2"),
                B("shift", "08:00", "17:00", "b", "South", "INS") with { SecondaryRegions = "North" },
            ]
        );
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
        using var factory = new ApiFactory(db, Now);
        var client = factory.CreateClient();
        foreach (var url in new[] { "/api/v1/capacity.xlsx", "/api/v1/capacity.xlsx?region=North" })
        {
            using var wb = Open(await (await client.GetAsync(url)).Content.ReadAsByteArrayAsync());
            var north = wb.Worksheet(CapacityExport.InstallSheet).Column(1).CellsUsed().First(c => c.GetString() == "North").WorksheetRow().Cell(2);
            // South gives 3 windows (4/4 down to 1/1); North has 3 of 7 free.
            Assert.Equal(3.0 / 7, north.GetDouble(), 6);
            Assert.Equal("0%", north.Style.NumberFormat.Format);
        }
    }

    static readonly DateOnly Wednesday = new(2026, 10, 7);

    static Block OnWednesday(Block b) =>
        b with { WorkDate = Wednesday, StartsAt = Wednesday.ToDateTime(TimeOnly.FromDateTime(b.StartsAt)), EndsAt = Wednesday.ToDateTime(TimeOnly.FromDateTime(b.EndsAt)) };

    static string CellText(IXLWorksheet ws, string area, int column) =>
        ws.Column(1).CellsUsed().First(c => c.GetString() == area).WorksheetRow().Cell(column).GetString();

    static void SeedWednesday(TestDatabase db, params Block[] extra)
    {
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        feed.Blocks.AddRange(extra);
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
    }

    // A holiday is time off on every tech, however a view filters them.
    [DbFact]
    public async Task A_day_every_tech_is_off_reads_closed_in_every_area_and_has_no_summary_rows()
    {
        using var db = new TestDatabase();
        SeedWednesday(
            db,
            B("shift", "08:00", "17:00", "a", "North", "INS"),
            B("shift", "08:00", "17:00", "b", "South", "INS"),
            OnWednesday(B("shift", "08:00", "17:00", "a", "North", "INS")),
            OnWednesday(B("shift", "08:00", "17:00", "b", "South", "INS")),
            OnWednesday(B("time_off", "00:00", "23:59", "a")),
            OnWednesday(B("time_off", "00:00", "23:59", "b"))
        );
        using var factory = new ApiFactory(db, Now);
        var client = factory.CreateClient();
        foreach (var url in new[] { "/api/v1/capacity.xlsx", "/api/v1/capacity.xlsx?region=North", "/api/v1/capacity.xlsx?skill=INS" })
        {
            using var wb = Open(await (await client.GetAsync(url)).Content.ReadAsByteArrayAsync());
            var ws = wb.Worksheet(CapacityExport.InstallSheet);
            var header = ws.Column(1).CellsUsed().First(c => c.GetString() == "Area").Address.RowNumber;
            Assert.Equal(["Tue 10/6", "Wed 10/7"], [ws.Cell(header, 2).GetText(), ws.Cell(header, 3).GetText()]);
            foreach (var area in url.Contains("region=North") ? new[] { "North" } : ["North", "South"])
            {
                Assert.NotEqual(InstallAvailability.Closed, CellText(ws, area, 2));
                Assert.Equal(InstallAvailability.Closed, CellText(ws, area, 3));
            }
            var summary = wb.Worksheet("Summary").RowsUsed().Skip(1).Select(r => r.Cell(1).GetDateTime()).Distinct();
            Assert.Equal([new DateTime(2026, 10, 6)], summary);
        }
    }

    // Closed is judged on every tech, so a skill filter that leaves only techs on time off still says No Techs.
    [DbFact]
    public async Task A_skill_filter_whose_techs_are_all_off_on_a_normal_day_reads_no_techs()
    {
        using var db = new TestDatabase();
        List<Block> blocks =
        [
            OnWednesday(B("shift", "08:00", "17:00", "a", "North", "INS")),
            OnWednesday(B("time_off", "00:00", "23:59", "a")),
        ];
        for (var i = 0; i < 9; i++)
            blocks.Add(OnWednesday(B("shift", "08:00", "17:00", $"w{i}", "South", "VOI")));
        blocks.Add(B("shift", "08:00", "17:00", "a", "North", "INS"));
        SeedWednesday(db, [.. blocks]);
        using var factory = new ApiFactory(db, Now);
        using var wb = Open(await (await factory.CreateClient().GetAsync("/api/v1/capacity.xlsx?skill=INS")).Content.ReadAsByteArrayAsync());
        Assert.Equal(InstallAvailability.NoTechs, CellText(wb.Worksheet(CapacityExport.InstallSheet), "North", 3));
    }

    // The Summary lends like the grid: the filter picks the area shown, not the techs that lend to it.
    [DbFact]
    public async Task A_region_filter_still_borrows_techs_in_the_summary()
    {
        using var db = new TestDatabase();
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        feed.Blocks.AddRange(
            [
                B("shift", "08:00", "12:00", "a", "North", "INS"),
                B("job", "08:00", "12:00", "a", reference: "j1"),
                B("shift", "08:00", "12:00", "b", "South", "INS") with { SecondaryRegions = "North" },
                B("shift", "08:00", "12:00", "c", "South", "INS"),
            ]
        );
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
        using var factory = new ApiFactory(db, Now);
        var client = factory.CreateClient();
        foreach (var url in new[] { "/api/v1/capacity.xlsx", "/api/v1/capacity.xlsx?region=North" })
        {
            using var wb = Open(await (await client.GetAsync(url)).Content.ReadAsByteArrayAsync());
            var north = wb.Worksheet("Summary").RowsUsed().First(r => r.Cell(2).GetString() == "North");
            Assert.Equal((1.0, 1.0), (north.Cell(4).GetDouble(), north.Cell(5).GetDouble()));
        }
        using var filtered = Open(await (await client.GetAsync("/api/v1/capacity.xlsx?region=North")).Content.ReadAsByteArrayAsync());
        Assert.DoesNotContain(filtered.Worksheet("Summary").RowsUsed().Skip(1), r => r.Cell(2).GetString() == "South");
    }

    // The Summary's dates come from every area's techs, so a filtered sheet keeps a Sunday only another area works.
    [DbFact]
    public async Task A_region_filter_keeps_a_sunday_that_only_another_area_works()
    {
        using var db = new TestDatabase();
        var generated = new DateTimeOffset(2026, 10, 6, 11, 5, 0, TimeSpan.Zero);
        var sunday = new DateOnly(2026, 10, 11);
        Block Sunday(Block b) => b with { WorkDate = sunday, StartsAt = sunday.ToDateTime(TimeOnly.FromDateTime(b.StartsAt)), EndsAt = sunday.ToDateTime(TimeOnly.FromDateTime(b.EndsAt)) };
        var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = generated };
        feed.Blocks.AddRange(
            [
                Sunday(B("shift_tc", "08:00", "12:00", "b", "South", "INS") with { SecondaryRegions = "North" }),
                Sunday(B("shift_tc", "08:00", "12:00", "c", "South", "INS") with { SecondaryRegions = "North" }),
                Sunday(B("shift_tc", "08:00", "12:00", "d", "South", "INS")),
                Sunday(B("ticket_unassigned", "08:00", "10:00", "", "North", reference: "u1") with { Department = "TC" }),
            ]
        );
        new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, generated, feed);
        using var factory = new ApiFactory(db, Now);
        var client = factory.CreateClient();
        foreach (var url in new[] { "/api/v1/capacity.xlsx?calendar=tc&start=2026-10-09", "/api/v1/capacity.xlsx?calendar=tc&start=2026-10-09&region=North" })
        {
            using var wb = Open(await (await client.GetAsync(url)).Content.ReadAsByteArrayAsync());
            var north = wb.Worksheet("Summary").RowsUsed().Skip(1).First(r => r.Cell(2).GetString() == "North" && r.Cell(1).GetDateTime() == sunday.ToDateTime(TimeOnly.MinValue));
            Assert.Equal((2.0, 1.0), (north.Cell(4).GetDouble(), north.Cell(5).GetDouble()));
        }
    }

    [DbTheory]
    [InlineData("9999-12-31")]
    [InlineData("9999-12-11")]
    public async Task A_start_too_close_to_the_last_date_is_rejected(string start)
    {
        using var db = new TestDatabase();
        Seed(db);
        using var factory = new ApiFactory(db, Now);
        Assert.Equal((HttpStatusCode)422, (await factory.CreateClient().GetAsync($"/api/v1/capacity.xlsx?start={start}")).StatusCode);
    }

    [DbFact]
    public async Task A_start_with_room_for_the_whole_span_still_works()
    {
        using var db = new TestDatabase();
        Seed(db);
        using var factory = new ApiFactory(db, Now);
        Assert.True((await factory.CreateClient().GetAsync("/api/v1/capacity.xlsx?start=9999-12-10")).IsSuccessStatusCode);
    }

    // Weeks count from the start even when it is a Sunday nobody works: the heading names the whole week.
    [DbFact]
    public async Task An_unworked_sunday_start_leaves_its_week_six_columns_wide()
    {
        using var db = new TestDatabase();
        Seed(db);
        using var factory = new ApiFactory(db, Now);
        using var wb = Open(await (await factory.CreateClient().GetAsync("/api/v1/capacity.xlsx?start=2026-10-11")).Content.ReadAsByteArrayAsync());
        var ws = wb.Worksheet(CapacityExport.InstallSheet);
        var headers = ws.Column(1).CellsUsed().Where(c => c.GetString() == "Area").Select(c => c.Address.RowNumber).ToList();
        Assert.Equal(
            ["Week 1: Sun 10/11 - Sat 10/17", "Week 2: Sun 10/18 - Sat 10/24", "Week 3: Sun 10/25 - Sat 10/31"],
            headers.Select(h => ws.Cell(h - 1, 1).GetText())
        );
        Assert.Equal(["Area", "Mon 10/12", "Tue 10/13", "Wed 10/14", "Thu 10/15", "Fri 10/16", "Sat 10/17", "6-Day Total"], ws.Row(headers[0]).CellsUsed().Select(c => c.GetString()));
        Assert.Equal(new DateTime(2026, 10, 31), About(wb)["Filter: to"].GetDateTime());
    }

    [DbFact]
    public async Task Only_the_install_calendar_gets_the_availability_sheet()
    {
        using var db = new TestDatabase();
        Seed(db);
        using var factory = new ApiFactory(db, Now);
        var client = factory.CreateClient();
        using var install = Open(await (await client.GetAsync("/api/v1/capacity.xlsx")).Content.ReadAsByteArrayAsync());
        Assert.Equal(CapacityExport.InstallSheet, install.Worksheets.First().Name);
        using var tc = Open(await (await client.GetAsync("/api/v1/capacity.xlsx?calendar=tc")).Content.ReadAsByteArrayAsync());
        Assert.DoesNotContain(tc.Worksheets, ws => ws.Name == CapacityExport.InstallSheet);
    }

    [DbFact]
    public async Task Bad_filters_are_rejected_like_the_calendar()
    {
        using var db = new TestDatabase();
        Seed(db);
        using var factory = new ApiFactory(db, Now);
        var client = factory.CreateClient();
        Assert.Equal((HttpStatusCode)422, (await client.GetAsync("/api/v1/capacity.xlsx?calendar=both")).StatusCode);
    }
}
