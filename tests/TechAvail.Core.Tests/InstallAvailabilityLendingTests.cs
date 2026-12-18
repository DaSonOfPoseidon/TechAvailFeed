using TechAvail.Core.Parsing;

namespace TechAvail.Core.Tests;

// Secondary-region lending: docs/business-rules.md#secondary-regions
public partial class InstallAvailabilityTests
{
    static TechDay Lends(TechDay tech, params string[] secondary) => tech with { SecondaryRegions = secondary };

    static InstallGrid Lending(IEnumerable<TechDay> techs, IEnumerable<Block>? demand = null, string? region = null, int days = 1, DateOnly? start = null) =>
        InstallAvailability.Build(techs, demand ?? [], Dates(start ?? Friday, days), start ?? Friday, region: region);

    static AvailabilityCell CellOf(InstallGrid grid, string area, int day = 0) => Row(grid, area).Days[day];

    static IEnumerable<AvailabilityCell> AllCells(InstallGrid grid) => grid.Rows.SelectMany(r => r.Days.Append(r.Total));

    // A Full area: its one tech has nothing free.
    static TechDay FullArea(string region, int bookable = 4, string tech = "c1") => Windowed(Friday, region, tech, bookable);

    // A home that is all free, so it can lend until its last window.
    static TechDay SlowHome(string tech, string home, int windows, params string[] secondary) =>
        Lends(Windowed(Friday, home, tech, windows, [.. new[] { 8, 10, 13, 15, 17 }.Take(windows)]), secondary);

    [Fact]
    public void Secondary_techs_fill_a_full_area_only_while_home_stays_open()
    {
        // Marshall is 5/10 free: it gives one window at a time, down to 3/8 (38%); a third would leave 2/7 (29%).
        var grid = Lending([FullArea("Carrollton"), Lends(Windowed(Friday, "Marshall", "m1", 10, 8, 10, 13, 15, 17), "Carrollton")]);
        var carrollton = CellOf(grid, "Carrollton");
        Assert.Equal((2, 6, 2, InstallAvailability.Open), (carrollton.Free, carrollton.Bookable, carrollton.Borrowed, carrollton.Status));
        var marshall = CellOf(grid, "Marshall");
        Assert.Equal((3, 8, 0, InstallAvailability.Open), (marshall.Free, marshall.Bookable, marshall.Borrowed, marshall.Status));
        // Windows only move: 5 free before, 5 now.
        Assert.Equal(5, grid.Rows.Sum(r => r.Days[0].Free));
    }

    [Fact]
    public void A_full_area_takes_every_window_the_home_can_give_not_just_enough_for_thirty_percent()
    {
        // Carrollton would read 33% after 2 windows; Marshall (5/6) can give 4 before 0/1 would read Full.
        var grid = Lending([FullArea("Carrollton"), SlowHome("m1", "Marshall", 5, "Carrollton")]);
        Assert.Equal((4, 8, 4), (CellOf(grid, "Carrollton").Free, CellOf(grid, "Carrollton").Bookable, CellOf(grid, "Carrollton").Borrowed));
        Assert.Equal((1, 1), (CellOf(grid, "Marshall").Free, CellOf(grid, "Marshall").Bookable));
    }

    [Fact]
    public void A_limited_area_borrows_nothing_even_from_a_slow_home()
    {
        var grid = Lending([Windowed(Friday, "Carrollton", "c1", 10, 8), SlowHome("m1", "Marshall", 5, "Carrollton")]);
        var carrollton = CellOf(grid, "Carrollton");
        Assert.Equal((1, 10, 0, InstallAvailability.Limited), (carrollton.Free, carrollton.Bookable, carrollton.Borrowed, carrollton.Status));
        Assert.Equal(5, CellOf(grid, "Marshall").Free);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void A_home_that_is_limited_or_exactly_at_the_floor_gives_nothing(int free)
    {
        // 3/10 is Open at exactly 30% but 2/9 would be 22%; 2/10 is Limited already.
        var home = Lends(Windowed(Friday, "Marshall", "m1", 10, [.. new[] { 8, 10, 13 }.Take(free)]), "Carrollton");
        var carrollton = CellOf(Lending([FullArea("Carrollton"), home]), "Carrollton");
        // m1 still has a window free, but an area it can't lend to stays red.
        Assert.Equal((0, 4, 0, InstallAvailability.Full), (carrollton.Free, carrollton.Bookable, carrollton.Borrowed, carrollton.Status));
    }

    [Fact]
    public void A_home_lends_while_its_rounded_percent_stays_open_so_a_large_one_at_30_percent_can_give()
    {
        // 45/150 is 30%; after one window, 44/149 still rounds to 30%. 3/10 would drop to 2/9 (22%), so it gives nothing.
        var large = Day(Friday, "Marshall", 45, 150, "m1") with
        {
            FreeWindowStarts = [.. Enumerable.Range(0, 45).Select(i => Friday.ToDateTime(TimeOnly.MinValue).AddMinutes(i))],
        };
        var grid = Lending([FullArea("Carrollton"), Lends(large, "Carrollton")]);
        Assert.Equal(1, CellOf(grid, "Carrollton").Borrowed);
        var marshall = CellOf(grid, "Marshall");
        Assert.Equal((44, 149, InstallAvailability.Open), (marshall.Free, marshall.Bookable, marshall.Status));

        var small = CellOf(Lending([FullArea("Carrollton"), Lends(Windowed(Friday, "Marshall", "m1", 10, 8, 10, 13), "Carrollton")]), "Carrollton");
        Assert.Equal((0, InstallAvailability.Full), (small.Borrowed, small.Status));
    }

    [Fact]
    public void A_full_area_with_no_free_secondary_tech_stays_full()
    {
        // Marshall lists Carrollton but has nothing free; Albany has windows but doesn't list it.
        var grid = Lending([FullArea("Carrollton"), Lends(Windowed(Friday, "Marshall", "m1", 4), "Carrollton"), Windowed(Friday, "Albany", "a1", 10, 8, 10, 13, 15)]);
        var carrollton = CellOf(grid, "Carrollton");
        Assert.Equal((InstallAvailability.Full, 0), (carrollton.Status, carrollton.Borrowed));
    }

    [Fact]
    public void A_borrowed_cell_that_shows_zero_percent_reads_full()
    {
        // 1/301 rounds to 0%, which alone would read Full.
        var grid = Lending([Day(Friday, "Carrollton", 0, 300, "c1"), Lends(Windowed(Friday, "Marshall", "m1", 2, 8, 10), "Carrollton")]);
        var carrollton = CellOf(grid, "Carrollton");
        Assert.Equal((1, 301, 1, InstallAvailability.Full), (carrollton.Free, carrollton.Bookable, carrollton.Borrowed, carrollton.Status));
    }

    [Fact]
    public void Lent_windows_the_backlog_used_leave_the_area_full()
    {
        // m1's one window goes to Carrollton, whose unassigned job takes it. m3 keeps the home slow and doesn't list it.
        TechDay[] techs =
        [
            FullArea("Carrollton"),
            Lends(Windowed(Friday, "Marshall", "m1", 1, 8), "Carrollton"),
            Windowed(Friday, "Marshall", "m3", 3, 8, 10, 13),
        ];
        var carrollton = CellOf(Lending(techs, [Unassigned(Friday, "Carrollton", "08:00", "10:00")]), "Carrollton");
        Assert.Equal((0, 5, 1, InstallAvailability.Full), (carrollton.Free, carrollton.Bookable, carrollton.Borrowed, carrollton.Status));
    }

    [Fact]
    public void Unplaced_work_takes_a_lent_window_it_overlaps_and_stays_unplaced_when_it_overlaps_none()
    {
        // m1 lends its earliest window (8-10) and keeps 10-12.
        TechDay[] techs = [FullArea("Carrollton"), Lends(Windowed(Friday, "Marshall", "m1", 2, 8, 10), "Carrollton")];
        Assert.Equal(1, CellOf(Lending(techs, [Unassigned(Friday, "Carrollton", "13:00", "15:00")]), "Carrollton").Free);
        var placed = CellOf(Lending(techs, [Unassigned(Friday, "Carrollton", "08:00", "10:00")]), "Carrollton");
        Assert.Equal((0, 5, 1), (placed.Free, placed.Bookable, placed.Borrowed));
    }

    [Fact]
    public void An_area_with_no_working_techs_borrows_windows()
    {
        var lender = SlowHome("m1", "Marshall", 5, "Carrollton");
        var noTechs = CellOf(Lending([Off(Friday, "Carrollton"), lender]), "Carrollton");
        Assert.Equal((4, 4, 4, InstallAvailability.Open, 1.0), (noTechs.Free, noTechs.Bookable, noTechs.Borrowed, noTechs.Status, noTechs.Share));

        // Carrollton has a tech only on Saturday, so Friday is Closed: no one is scheduled.
        var closed = Lending([Windowed(Saturday, "Carrollton", "c1", 4), lender], days: 2);
        var friday = CellOf(closed, "Carrollton");
        Assert.Equal((4, 4, 4, InstallAvailability.Open), (friday.Free, friday.Bookable, friday.Borrowed, friday.Status));
        Assert.Equal(InstallAvailability.Full, CellOf(closed, "Carrollton", 1).Status);
    }

    [Fact]
    public void Nothing_is_lent_on_a_sunday()
    {
        var grid = Lending([Windowed(Sunday, "Carrollton", "c1", 4), Lends(Windowed(Sunday, "Marshall", "m1", 4, 8, 10), "Carrollton")], start: Sunday);
        Assert.All(AllCells(grid), c => Assert.Equal((InstallAvailability.Closed, 0), (c.Status, c.Borrowed)));
    }

    [Fact]
    public void A_lender_serves_borrowers_in_name_order_and_never_gives_a_window_twice()
    {
        var grid = Lending([FullArea("Carrollton"), FullArea("Albany", 4, "a1"), SlowHome("m1", "Marshall", 5, "Carrollton", "Albany")]);
        // Albany comes first and takes all 4 windows Marshall can give; Carrollton gets none.
        Assert.Equal((4, 4), (CellOf(grid, "Albany").Free, CellOf(grid, "Albany").Borrowed));
        var carrollton = CellOf(grid, "Carrollton");
        Assert.Equal((0, 0, InstallAvailability.Full), (carrollton.Free, carrollton.Borrowed, carrollton.Status));
        Assert.Equal(5, grid.Rows.Sum(r => r.Days[0].Free));
    }

    [Fact]
    public void A_tech_on_time_off_lends_nothing()
    {
        var off = Lends(Off(Friday, "Marshall", "m1"), "Carrollton");
        var carrollton = CellOf(Lending([FullArea("Carrollton"), off, Windowed(Friday, "Marshall", "m2", 5, 8, 10, 13, 15, 17)]), "Carrollton");
        Assert.Equal((InstallAvailability.Full, 0), (carrollton.Status, carrollton.Borrowed));
    }

    [Fact]
    public void A_region_filter_shows_one_area_but_lending_still_uses_every_area()
    {
        // m1 can give one window before Marshall (2/4) drops under 30%. Albany is first in name order and takes it.
        TechDay[] techs =
        [
            FullArea("Carrollton"),
            FullArea("Albany", 4, "a1"),
            Lends(Windowed(Friday, "Marshall", "m1", 2, 8, 10), "Carrollton", "Albany"),
            Windowed(Friday, "Marshall", "m2", 2),
        ];
        var all = Lending(techs);
        var filtered = Lending(techs, region: "Carrollton");
        Assert.Equal(1, CellOf(all, "Albany").Borrowed);
        Assert.Equal(0, CellOf(all, "Carrollton").Borrowed);
        Assert.Equal(["Carrollton"], filtered.Rows.Select(r => r.Area));
        Assert.Equal(CellOf(all, "Carrollton"), CellOf(filtered, "Carrollton"));
    }

    [Fact]
    public void A_region_filter_for_an_area_without_techs_borrows_nothing_as_the_sheet_has_no_row_for_it()
    {
        TechDay[] techs = [SlowHome("m1", "Marshall", 5, "Carrollton")];
        var all = Lending(techs);
        Assert.Equal(["Marshall"], all.Rows.Select(r => r.Area));
        var marshall = CellOf(all, "Marshall");
        Assert.Equal((5, 5, 0), (marshall.Free, marshall.Bookable, marshall.Borrowed));
        var carrollton = CellOf(Lending(techs, region: "Carrollton"), "Carrollton");
        Assert.Equal((InstallAvailability.Closed, 0, 0), (carrollton.Status, carrollton.Free, carrollton.Borrowed));
    }

    [Fact]
    public void A_territory_filter_inside_a_group_counts_only_that_territory_but_still_borrows()
    {
        // Jefferson City's four free windows keep the area Open; the territory filter leaves them out, so it borrows.
        TechDay[] techs =
        [
            FullArea("Columbia Core"),
            Windowed(Friday, "Jefferson City Area", "j1", 4, 8, 10, 13, 15),
            SlowHome("m1", "Marshall", 5, "Central MO"),
        ];
        var area = CellOf(Lending(techs, region: "Central MO"), "Central MO");
        Assert.Equal((4, 8, 0), (area.Free, area.Bookable, area.Borrowed));
        var territory = CellOf(Lending(techs, region: "Columbia Core"), "Central MO");
        Assert.Equal((4, 8, 4), (territory.Free, territory.Bookable, territory.Borrowed));
    }

    [Fact]
    public void A_secondary_region_with_no_cell_is_not_lent_to()
    {
        var grid = Lending([SlowHome("m1", "Marshall", 5, "Nowhere")]);
        Assert.Equal(["Marshall"], grid.Rows.Select(r => r.Area));
        Assert.Equal(5, CellOf(grid, "Marshall").Free);
    }

    [Fact]
    public void A_lent_window_adds_its_start_to_the_windows_listed_for_the_area()
    {
        // Carrollton's own techs cover 8-12; m1 lends its only free window, 5-7.
        TechDay[] techs =
        [
            FullArea("Carrollton") with { BookableWindowStarts = [new(2026, 10, 16, 8, 0, 0), new(2026, 10, 16, 10, 0, 0)] },
            Lends(Windowed(Friday, "Marshall", "m1", 1, 17), "Carrollton"),
            Windowed(Friday, "Marshall", "m3", 3, 8, 10, 13),
        ];
        Assert.Equal([8, 10, 17], Lending(techs, region: "Carrollton").WindowStarts);
    }

    [Fact]
    public void A_secondary_region_inside_a_group_lends_to_the_whole_area()
    {
        var grid = Lending([FullArea("Jefferson City Area"), SlowHome("m1", "Marshall", 5, "Columbia Core")]);
        var area = CellOf(grid, "Central MO");
        Assert.Equal((4, 8, 4), (area.Free, area.Bookable, area.Borrowed));
    }

    [Fact]
    public void A_secondary_region_in_the_techs_own_area_changes_nothing()
    {
        var grid = Lending([FullArea("Jefferson City Area"), Lends(Windowed(Friday, "Columbia Core", "m1", 5, 8, 10, 13, 15, 17), "Jefferson City Area")]);
        var area = CellOf(grid, "Central MO");
        Assert.Equal((5, 9, 0, InstallAvailability.Open), (area.Free, area.Bookable, area.Borrowed, area.Status));
    }

    [Fact]
    public void With_no_secondary_regions_the_cells_are_the_plain_ones()
    {
        var grid = Lending(
            [
                Windowed(Friday, "Albany", "a1", 4),
                Windowed(Friday, "Boonville", "b1", 10, 8),
                Windowed(Friday, "Carrollton", "c1", 4, 8, 10, 13),
                Off(Friday, "Dexter"),
                Windowed(Saturday, "Everton", "e1", 4),
            ],
            [Unassigned(Friday, "Carrollton", "08:00", "10:00")],
            days: 2
        );
        Assert.Equal(
            [
                (0, 4, (double?)0.0, "Full", "Closed"),
                (1, 10, 0.1, "Limited", "Closed"),
                (2, 4, 0.5, "Open", "Closed"),
                (0, 0, null, "No Techs", "Closed"),
                (0, 0, null, "Closed", "Full"),
            ],
            grid.Rows.Select(r => (r.Days[0].Free, r.Days[0].Bookable, r.Days[0].Share, r.Days[0].Status, r.Days[1].Status))
        );
        Assert.All(AllCells(grid), c => Assert.Equal(0, c.Borrowed));
    }

    [Fact]
    public void The_total_reads_its_own_percent()
    {
        // Friday borrows 1 window; Saturday gets no help; the week is 1/601, which rounds to 0%.
        TechDay[] borrowed =
        [
            Day(Friday, "Carrollton", 0, 300, "c1"),
            Day(Saturday, "Carrollton", 0, 300, "c1"),
            Lends(Windowed(Friday, "Marshall", "m1", 2, 8, 10), "Carrollton"),
        ];
        var total = Row(Lending(borrowed, days: 2), "Carrollton").Total;
        Assert.Equal((1, 601, 1, InstallAvailability.Full), (total.Free, total.Bookable, total.Borrowed, total.Status));
    }

    [Fact]
    public void Exceptions_use_the_final_statuses()
    {
        var grid = Lending([FullArea("Carrollton"), FullArea("Albany", 4, "a1"), SlowHome("m1", "Marshall", 5, "Carrollton")]);
        Assert.Contains("Albany - Full", grid.Exceptions);
        Assert.DoesNotContain("Carrollton - Full", grid.Exceptions);
    }

    static Dictionary<(string Key, DateOnly Date), int> Lent(TechDay[] techs, int days = 1, bool grouped = true, string? region = null) =>
        InstallAvailability.LentWindows(techs, [], Dates(Friday, days), grouped, techs.Select(t => t.Region), region).Lent;

    // The calendar's count of borrowed windows is the sheet's Borrowed for the same area and date.
    [Fact]
    public void The_calendar_lends_the_windows_the_sheet_borrows()
    {
        TechDay[] techs = [FullArea("Carrollton"), SlowHome("m1", "Marshall", 5, "Carrollton"), FullArea("Albany", 4, "a1")];
        var grid = Lending(techs);
        var lent = Lent(techs);
        Assert.Equal(grid.Rows.Where(r => r.Days[0].Borrowed > 0).Select(r => (r.Area, r.Days[0].Borrowed)), lent.Select(l => (l.Key.Key, l.Value)));
        Assert.Equal(4, lent[("Carrollton", Friday)]);
        // Marshall gave those 4 windows away, which is what its sheet cell lost.
        Assert.Equal(4, InstallAvailability.LentWindows(techs, [], Dates(Friday, 1), true, techs.Select(t => t.Region)).Given[("Marshall", Friday)]);
    }

    [Fact]
    public void Nothing_is_lent_on_a_closed_date_by_the_sheet_or_the_calendar()
    {
        TechDay[] techs = [FullArea("Carrollton"), SlowHome("m1", "Marshall", 5, "Carrollton")];
        HashSet<DateOnly> closed = [Friday];
        Assert.Equal(4, CellOf(Lending(techs), "Carrollton").Borrowed);

        var grid = InstallAvailability.Build(techs, [], Dates(Friday, 1), Friday, closedDates: closed);
        Assert.Equal((0, 5), (CellOf(grid, "Carrollton").Borrowed, CellOf(grid, "Marshall").Free));

        var calendar = InstallAvailability.LentWindows(techs, [], Dates(Friday, 1), true, techs.Select(t => t.Region), closedDates: closed);
        Assert.Empty(calendar.Lent);
        Assert.Empty(calendar.Given);
    }

    [Fact]
    public void A_closed_date_does_not_stop_lending_on_another_date()
    {
        TechDay[] techs = [FullArea("Carrollton"), SlowHome("m1", "Marshall", 5, "Carrollton")];
        var grid = InstallAvailability.Build(techs, [], Dates(Friday, 1), Friday, closedDates: new HashSet<DateOnly> { Saturday });
        Assert.Equal(4, CellOf(grid, "Carrollton").Borrowed);
    }

    [Fact]
    public void A_region_filter_picks_the_cell_but_not_the_lenders()
    {
        TechDay[] techs = [FullArea("Carrollton"), SlowHome("m1", "Marshall", 5, "Carrollton")];
        Assert.Equal(4, Lent(techs, region: "Carrollton")[("Carrollton", Friday)]);
        // Marshall lends but borrows nothing, so its own filter shows no lent windows.
        Assert.Empty(Lent(techs, region: "Marshall"));
    }

    [Fact]
    public void Ungrouped_territories_in_one_area_lend_to_each_other_and_grouped_ones_do_not()
    {
        TechDay[] techs = [FullArea("Columbia Core"), SlowHome("m1", "Jefferson City Area", 5, "Columbia Core")];
        Assert.Equal(4, Lent(techs, grouped: false)[("Columbia Core", Friday)]);
        Assert.Empty(Lent(techs, grouped: true));
        // An area filter keeps every territory's own cell.
        Assert.Equal(4, Lent(techs, grouped: false, region: "Central MO")[("Columbia Core", Friday)]);
    }

    [Fact]
    public void A_cell_with_no_techs_that_day_still_borrows()
    {
        // Albany has a tech on Friday only; on Saturday its cell is Closed, so Marshall's Saturday windows go there.
        TechDay[] techs =
        [
            Windowed(Friday, "Albany", "a1", 4, 8),
            Lends(Windowed(Saturday, "Marshall", "m1", 4, 8, 10, 13, 15), "Albany"),
        ];
        Assert.True(Lent(techs, days: 2).ContainsKey(("Albany", Saturday)));
    }

    // Albany works Saturday only, but a Friday-only range lends to it all the same, as the longer range does.
    [Fact]
    public void Which_cells_can_borrow_does_not_depend_on_the_dates_asked_for()
    {
        TechDay[] techs = [Windowed(Saturday, "Albany", "a1", 4, 8), Lends(Windowed(Friday, "Marshall", "m1", 4, 8, 10, 13, 15), "Albany")];
        var friday = InstallAvailability.LentWindows(techs, [], Dates(Friday, 1), grouped: true, techs.Select(t => t.Region)).Lent;
        Assert.Equal(Lent(techs, days: 2)[("Albany", Friday)], friday[("Albany", Friday)]);
    }

    // Availability.SecondaryRegionsOf names a lender's region by its current name, so an old-named borrower must match it.
    [Fact]
    public void A_territory_the_feed_still_calls_by_its_old_name_borrows_ungrouped()
    {
        TechDay[] techs = [FullArea("Lamar-Webb City"), SlowHome("m1", "Marshall", 5, "Nevada-Lamar")];
        Assert.Equal(4, Lent(techs, grouped: false)[("Nevada-Lamar", Friday)]);
        Assert.Equal(4, Lent(techs, grouped: false, region: "Lamar-Webb City")[("Nevada-Lamar", Friday)]);
    }

    // One territory sent under both names, as when a snapshot spans the rename: either name as the filter selects both
    // names' techs, so the shared cell reads the same as unfiltered and borrows nothing it would not borrow there.
    [Fact]
    public void A_filter_on_either_name_of_a_renamed_territory_keeps_both_names_techs()
    {
        TechDay[] techs = [FullArea("Lamar-Webb City"), SlowHome("n1", "Nevada-Lamar", 5), SlowHome("m1", "Marshall", 5, "Nevada-Lamar")];
        var unfiltered = Lent(techs, grouped: false);
        Assert.Empty(unfiltered);
        Assert.Equal(unfiltered, Lent(techs, grouped: false, region: "Lamar-Webb City"));
        Assert.Equal(unfiltered, Lent(techs, grouped: false, region: "Nevada-Lamar"));
        Assert.Equal(CellOf(Lending(techs), "Nevada-Lamar"), CellOf(Lending(techs, region: "Lamar-Webb City"), "Nevada-Lamar"));
    }

    // A region with no shifts in the feed is no borrower, whichever region the request filters on.
    [Fact]
    public void A_region_filter_does_not_make_a_region_a_borrower()
    {
        TechDay[] techs = [SlowHome("m1", "Marshall", 5, "Albany")];
        Assert.Empty(Lent(techs));
        Assert.Empty(Lent(techs, region: "Albany"));
    }
}
