using TechAvail.Core.Parsing;

namespace TechAvail.Core.Tests;

public partial class InstallAvailabilityTests
{
    static readonly DateOnly Friday = new(2026, 10, 16);
    static readonly DateOnly Saturday = new(2026, 10, 17);
    static readonly DateOnly Sunday = new(2026, 10, 18);
    static readonly DateOnly Monday = new(2026, 10, 19);

    static TechDay Day(DateOnly date, string region, int free, int bookable, string tech = "t1", double available = 8, bool onTimeOff = false) =>
        new(date, tech, tech, region, "INS", [], [], [], [], 0, 0, 0, available, 0, 0, 0, 0, onTimeOff, free, bookable);

    static TechDay Off(DateOnly date, string region, string tech = "t1") => Day(date, region, 0, 0, tech, available: 0, onTimeOff: true);

    // A tech whose free booking windows start at the given hours.
    static TechDay Windowed(DateOnly date, string region, string tech, int bookable, params int[] freeHours) =>
        Day(date, region, freeHours.Length, bookable, tech) with
        {
            FreeWindowStarts = [.. freeHours.Select(h => date.ToDateTime(new TimeOnly(h, 0)))],
        };

    static Block Unassigned(DateOnly date, string region, string start, string end, string refId = "u1") =>
        new()
        {
            Kind = "job_unassigned",
            WorkDate = date,
            TechId = "",
            TechName = "",
            StartsAt = date.ToDateTime(TimeOnly.Parse(start)),
            EndsAt = date.ToDateTime(TimeOnly.Parse(end)),
            RefId = refId,
            Status = "A",
            Region = region,
            Skills = "INS",
        };

    static AvailabilityCell Placed(IEnumerable<TechDay> techs, IEnumerable<Block> demand, DateOnly? date = null, string? region = "Carrollton") =>
        InstallAvailability.Build(techs, demand, Dates(date ?? Friday, 1), date ?? Friday, region: region).Rows[0].Days[0];

    static List<DateOnly> Dates(DateOnly start, int days) => [.. Enumerable.Range(0, days).Select(start.AddDays)];

    static Block Shift(DateOnly date, string start, string end, string tech = "t1") =>
        new()
        {
            Kind = "shift",
            WorkDate = date,
            TechId = tech,
            TechName = tech,
            StartsAt = date.ToDateTime(TimeOnly.Parse(start)),
            EndsAt = date.ToDateTime(TimeOnly.Parse(end)),
            RefId = $"{tech}-{date:MMdd}",
            Status = "A",
            Region = "Carrollton",
            Skills = "INS",
        };

    // The grid built from real tech days, as the export does.
    static InstallGrid GridFrom(List<Block> blocks, params DateOnly[] dates)
    {
        var days = Availability.TechDays(blocks, new DateTime(2026, 10, 1, 6, 0, 0));
        return InstallAvailability.Build(days, [], dates, dates[0], closedDates: Availability.ClosedDates(days));
    }

    static AvailabilityRow Row(InstallGrid grid, string area) => grid.Rows.Single(r => r.Area == area);

    [Fact]
    public void Window_starts_list_only_windows_a_tech_could_take()
    {
        // 5-7 closed: nobody covers 17:00-19:00.
        Assert.Equal([8, 10, 13, 15], GridFrom([Shift(Friday, "08:00", "17:00")], Friday).WindowStarts);
        Assert.Equal([8, 10, 13, 15, 17], GridFrom([Shift(Friday, "08:00", "17:00"), Shift(Friday, "10:00", "19:00", "t2")], Friday).WindowStarts);
        Assert.Equal([8, 10, 13, 15], GridFrom([Shift(Saturday, "08:00", "19:00")], Saturday).WindowStarts);
        Assert.Equal([9, 11, 14, 16], GridFrom([Shift(new DateOnly(2026, 10, 10), "08:00", "18:00")], new DateOnly(2026, 10, 10)).WindowStarts);
    }

    [Fact]
    public void Window_starts_ignore_days_outside_the_grid_and_closed_grids()
    {
        var blocks = new List<Block> { Shift(Friday, "08:00", "17:00"), Shift(Monday, "08:00", "19:00") };
        Assert.Equal([8, 10, 13, 15], GridFrom(blocks, Friday).WindowStarts);
        Assert.Equal([8, 10, 13, 15, 17], GridFrom(blocks, Friday, Monday).WindowStarts);
        Assert.Empty(GridFrom([Shift(Sunday, "08:00", "17:00")], Sunday).WindowStarts);
        Assert.Empty(InstallAvailability.Build([], [], Dates(Friday, 1), Friday).WindowStarts);
    }

    [Theory]
    [InlineData("8-10, 10-12, 1-3 and 3-5", 8, 10, 13, 15)]
    [InlineData("8-10, 10-12, 1-3, 3-5 and 5-7", 8, 10, 13, 15, 17)]
    [InlineData("9-11, 11-1, 2-4 and 4-6", 9, 11, 14, 16)]
    [InlineData("1-3 and 3-5", 13, 15)]
    [InlineData("8-10", 8)]
    [InlineData("")]
    public void Windows_read_as_twelve_hour_ranges(string expected, params int[] starts) =>
        Assert.Equal(expected, InstallAvailability.WindowList(starts));

    [Fact]
    public void A_renamed_territory_rolls_up_under_its_current_name()
    {
        Assert.Equal("Nevada-Lamar", InstallAvailability.AreaFor("Lamar-Webb City"));
        Assert.Equal("Nevada-Lamar", InstallAvailability.AreaFor("Nevada-Lamar"));
        Assert.DoesNotContain(InstallAvailability.Areas.SelectMany(a => a.Territories), t => t == "Lamar-Webb City");
    }

    [Theory]
    [InlineData("Harrisonville-Pleasant Hill")]
    [InlineData("Oak Grove-Odessa")]
    [InlineData("Clinton-Butler")]
    public void The_kc_territories_roll_up_into_kc_area(string territory) =>
        Assert.Equal("KC Area", InstallAvailability.AreaFor(territory));

    [Theory]
    [InlineData("Columbia Core", "Columbia Core", true)]
    [InlineData("Columbia Core", "Central MO", true)]
    [InlineData("Central MO", "Columbia Core", false)]
    [InlineData("Jefferson City Area", "Columbia Core", false)]
    [InlineData("Jefferson City Area", "STL Area", false)]
    [InlineData("Carrollton", "Carrollton", true)]
    [InlineData("Lamar-Webb City", "Nevada-Lamar", true)]
    [InlineData("Lamar-Webb City", "Lamar-Webb City", true)]
    [InlineData("Nevada-Lamar", "Lamar-Webb City", true)]
    [InlineData("Nevada-Lamar", "Nevada-Lamar", true)]
    [InlineData("Lamar-Webb City", "Central MO", false)]
    [InlineData("Carrollton", "Central MO", false)]
    [InlineData("", "", true)]
    [InlineData("Columbia Core", "", false)]
    [InlineData("Columbia Core", "Nowhere", false)]
    public void A_region_filter_takes_a_territory_or_its_area(string territory, string filter, bool expected) =>
        Assert.Equal(expected, InstallAvailability.InRegion(territory, filter));

    [Theory]
    [InlineData(0, "Full")]
    [InlineData(1, "Limited")]
    [InlineData(14, "Limited")]
    [InlineData(15, "Limited")]
    [InlineData(29, "Limited")]
    [InlineData(30, "Open")]
    [InlineData(100, "Open")]
    public void Status_follows_the_vps_thresholds(int percent, string status) => Assert.Equal(status, InstallAvailability.Status(percent));

    [Theory]
    [InlineData(29, 200, 15)]
    [InlineData(57, 200, 29)]
    [InlineData(1, 8, 13)]
    [InlineData(0, 0, 0)]
    public void Percent_rounds_half_up_exactly(int free, int bookable, int percent) => Assert.Equal(percent, InstallAvailability.Percent(free, bookable));

    [Theory]
    [InlineData(4, 1000, "Full")]
    [InlineData(5, 1000, "Limited")]
    [InlineData(149, 1000, "Limited")]
    [InlineData(29, 200, "Limited")]
    [InlineData(59, 200, "Open")]
    [InlineData(299, 1000, "Open")]
    public void Status_is_classified_on_the_shown_whole_percent(int free, int bookable, string status)
    {
        var cell = InstallAvailability.Build([Day(Friday, "Carrollton", free, bookable)], [], Dates(Friday, 1), Friday, region: "Carrollton").Rows[0].Days[0];
        Assert.Equal(status, cell.Status);
    }

    [Fact]
    public void Territories_roll_up_into_the_vps_areas_and_others_get_their_own_row()
    {
        var grid = InstallAvailability.Build(
            [
                Day(Friday, "Columbia Core", 1, 4, "a"),
                Day(Friday, "Jefferson City Area", 3, 4, "b"),
                Day(Friday, "Sedalia-La Monte", 2, 5, "c"),
                Day(Friday, "Springfield Area", 5, 5, "d"),
            ],
            [],
            Dates(Friday, 1),
            Friday
        );
        Assert.Equal(["Central MO", "Springfield Area", "WKLS"], grid.Rows.Select(r => r.Area));
        Assert.Equal((4, 8, "Open"), (Row(grid, "Central MO").Days[0].Free, Row(grid, "Central MO").Days[0].Bookable, Row(grid, "Central MO").Days[0].Status));
        Assert.Equal((2, 5), (Row(grid, "WKLS").Days[0].Free, Row(grid, "WKLS").Days[0].Bookable));
    }

    [Fact]
    public void An_area_with_no_techs_in_the_grid_has_no_row()
    {
        // Lamar-Webb City was renamed Nevada-Lamar: its last tech day is before the grid.
        var grid = InstallAvailability.Build(
            [Day(Friday.AddDays(-1), "Lamar-Webb City", 1, 4, "a"), Day(Friday, "Nevada-Lamar", 1, 4, "a"), Day(Saturday, "Carrollton", 1, 4, "b")],
            [],
            Dates(Friday, 2),
            Friday
        );
        Assert.Equal(["Carrollton", "Nevada-Lamar"], grid.Rows.Select(r => r.Area));
        Assert.Equal("Closed", Row(grid, "Carrollton").Days[0].Status);
    }

    [Fact]
    public void Techs_all_on_time_off_are_no_techs()
    {
        var grid = InstallAvailability.Build([Off(Friday, "Carrollton", "a"), Off(Friday, "Carrollton", "b")], [], Dates(Friday, 1), Friday, region: "Carrollton");
        var cell = Row(grid, "Carrollton").Days[0];
        Assert.Equal(("No Techs", null), (cell.Status, cell.Share));
        Assert.Equal("No Techs", Row(grid, "Carrollton").Total.Status);
    }

    [Fact]
    public void One_working_tech_beside_time_off_counts_their_windows()
    {
        var grid = InstallAvailability.Build([Off(Friday, "Carrollton", "a"), Day(Friday, "Carrollton", 2, 4, "b")], [], Dates(Friday, 1), Friday, region: "Carrollton");
        Assert.Equal((2, 4, "Open"), (Row(grid, "Carrollton").Days[0].Free, Row(grid, "Carrollton").Days[0].Bookable, Row(grid, "Carrollton").Days[0].Status));
    }

    [Fact]
    public void Working_techs_with_nothing_bookable_left_are_full_at_zero()
    {
        // Today after the last window started: the techs work, but no window can be booked.
        var grid = InstallAvailability.Build([Day(Friday, "Carrollton", 0, 0)], [], Dates(Friday, 1), Friday, region: "Carrollton");
        var cell = Row(grid, "Carrollton").Days[0];
        Assert.Equal(("Full", 0.0), (cell.Status, cell.Share));
    }

    [Fact]
    public void A_sunday_is_closed_even_with_time_off()
    {
        var grid = InstallAvailability.Build([Off(Sunday, "Carrollton")], [], Dates(Sunday, 1), Sunday, region: "Carrollton");
        Assert.Equal("Closed", Row(grid, "Carrollton").Days[0].Status);
    }

    [Fact]
    public void A_region_shows_only_its_area()
    {
        var grid = InstallAvailability.Build([Day(Friday, "Columbia Core", 1, 4)], [], Dates(Friday, 1), Friday, region: "Columbia Core");
        Assert.Equal(["Central MO"], grid.Rows.Select(r => r.Area));
    }

    [Fact]
    public void A_region_with_no_techs_scheduled_still_shows_its_area_as_closed()
    {
        var grid = InstallAvailability.Build([], [], Dates(Friday, 1), Friday, region: "Lebanon-Rolla");
        Assert.Equal((0, 0, "Closed"), (Row(grid, "Lebanon-Rolla").Days[0].Free, Row(grid, "Lebanon-Rolla").Days[0].Bookable, Row(grid, "Lebanon-Rolla").Days[0].Status));
    }

    [Fact]
    public void A_grid_ending_on_the_last_date_builds()
    {
        var grid = InstallAvailability.Build([Day(DateOnly.MaxValue, "Carrollton", 1, 4)], [], Dates(DateOnly.MaxValue, 1), DateOnly.MaxValue);
        Assert.Equal(1, Row(grid, "Carrollton").Days[0].Free);
    }

    [Fact]
    public void A_sunday_is_closed_and_the_total_sums_the_week()
    {
        var grid = InstallAvailability.Build(
            [Day(Saturday, "Carrollton", 1, 4), Day(Sunday, "Carrollton", 0, 0), Day(Friday, "Carrollton", 0, 6)],
            [],
            Dates(Friday, 3),
            Friday
        );
        var row = Row(grid, "Carrollton");
        Assert.Equal(["Full", "Limited", "Closed"], row.Days.Select(c => c.Status));
        Assert.Equal((1, 10, "Limited"), (row.Total.Free, row.Total.Bookable, row.Total.Status));
        Assert.Equal([Friday, Saturday, Sunday], grid.Days);
    }

    [Fact]
    public void Exceptions_list_each_unavailable_area_with_its_reason()
    {
        var grid = InstallAvailability.Build(
            [
                Day(Friday, "Carrollton", 0, 4, "a"),
                Off(Friday, "Lebanon-Rolla", "b"),
                Day(Friday, "Clinton-Butler", 4, 4, "c"),
                Day(Saturday, "Carrollton", 4, 4, "a"),
                Day(Saturday, "Lebanon-Rolla", 4, 4, "b"),
                Day(Saturday, "Clinton-Butler", 4, 4, "c"),
                Day(Monday, "Carrollton", 0, 4, "a"),
            ],
            [],
            Dates(Friday, 3),
            Friday
        );
        var friday = grid.Exceptions.SkipWhile(l => l != "Friday 10/16").TakeWhile(l => l != "").ToList();
        Assert.Equal("All areas have same day/next day availability with the following notes/exceptions:", grid.Exceptions[0]);
        Assert.Equal(["Friday 10/16", "Carrollton - Full", "Lebanon-Rolla - No Techs"], friday);
        Assert.DoesNotContain(friday, l => l.StartsWith("Clinton-Butler -"));
        // Every area is open on Saturday.
        Assert.DoesNotContain("Saturday 10/17", grid.Exceptions);
        Assert.DoesNotContain(grid.Exceptions, l => l.StartsWith("Monday"));
    }

    [Fact]
    public void Exceptions_say_so_when_nothing_is_closed()
    {
        var grid = InstallAvailability.Build([Day(Friday, "Carrollton", 4, 4), Day(Saturday, "Carrollton", 4, 4)], [], Dates(Friday, 2), Friday, region: "Carrollton");
        Assert.Equal(["All areas have same day/next day availability."], grid.Exceptions);
    }

    [Fact]
    public void A_day_every_area_is_closed_is_one_exception_for_all_areas()
    {
        var grid = InstallAvailability.Build([Day(Saturday, "Carrollton", 4, 4), Day(Sunday, "Carrollton", 0, 0)], [], Dates(Saturday, 2), Saturday, region: "Carrollton");
        Assert.Equal(
            ["All areas have same day/next day availability with the following notes/exceptions:", "", "Sunday 10/18", "All areas - Closed"],
            grid.Exceptions
        );
    }

    static Block TimeOff(DateOnly date, string tech) =>
        Shift(date, "00:00", "23:59", tech) with { Kind = "time_off", Region = "", Skills = "" };

    [Fact]
    public void A_day_every_tech_is_off_reads_closed_in_every_area()
    {
        var blocks = new List<Block>
        {
            Shift(Friday, "08:00", "17:00", "a"),
            Shift(Friday, "08:00", "17:00", "b") with { Region = "Columbia Core" },
            Shift(Saturday, "08:00", "17:00", "a"),
            Shift(Saturday, "08:00", "17:00", "b") with { Region = "Columbia Core" },
            TimeOff(Friday, "a"),
            TimeOff(Friday, "b"),
        };
        var grid = GridFrom(blocks, Friday, Saturday);
        Assert.Equal(["Carrollton", "Central MO"], grid.Rows.Select(r => r.Area));
        Assert.All(grid.Rows, r => Assert.Equal(("Closed", "Open"), (r.Days[0].Status, r.Days[1].Status)));
        Assert.Equal(
            ["All areas have same day/next day availability with the following notes/exceptions:", "", "Friday 10/16", "All areas - Closed"],
            grid.Exceptions
        );
    }

    [Fact]
    public void An_area_entirely_off_on_a_normal_day_still_reads_no_techs()
    {
        var blocks = new List<Block> { Shift(Friday, "08:00", "17:00", "a"), TimeOff(Friday, "a") };
        for (var i = 0; i < 9; i++)
            blocks.Add(Shift(Friday, "08:00", "17:00", $"w{i}") with { Region = "Columbia Core" });
        var grid = GridFrom(blocks, Friday);
        Assert.Equal("No Techs", Row(grid, "Carrollton").Days[0].Status);
    }

    // An installer who is on call works the closed day: their area keeps its windows, the rest read Closed, and nothing
    // is lent to the closed areas.
    [Fact]
    public void An_on_call_installer_on_a_closed_day_keeps_their_area_and_lends_nothing()
    {
        var blocks = new List<Block> { Shift(Friday, "08:00", "17:00", "oncall") with { Region = "Columbia Core", SecondaryRegions = "Carrollton" } };
        for (var i = 0; i < 9; i++)
        {
            blocks.Add(Shift(Friday, "08:00", "17:00", $"off{i}"));
            blocks.Add(TimeOff(Friday, $"off{i}"));
        }
        var grid = GridFrom(blocks, Friday);
        Assert.Equal(("Closed", 0), (Row(grid, "Carrollton").Days[0].Status, Row(grid, "Carrollton").Days[0].Borrowed));
        var columbia = Row(grid, "Central MO").Days[0];
        Assert.Equal((4, 4), (columbia.Free, columbia.Bookable));
    }

    [Fact]
    public void A_grid_with_no_install_techs_is_closed_everywhere()
    {
        var grid = InstallAvailability.Build([], [], [Saturday, Sunday], Saturday);
        Assert.Empty(grid.Rows);
        Assert.Equal(
            [
                "All areas have same day/next day availability with the following notes/exceptions:",
                "",
                "Saturday 10/17",
                "All areas - Closed",
                "",
                "Sunday 10/18",
                "All areas - Closed",
            ],
            grid.Exceptions
        );
    }

    [Fact]
    public void Next_day_is_the_next_date_in_the_grid()
    {
        // An empty Sunday is left out of the export, so Saturday's next day is Monday.
        var grid = InstallAvailability.Build([Day(Saturday, "Carrollton", 4, 4), Day(Monday, "Carrollton", 0, 4)], [], [Saturday, Monday], Saturday);
        Assert.Equal([Saturday, Monday], grid.Days);
        Assert.Equal(
            ["All areas have same day/next day availability with the following notes/exceptions:", "", "Monday 10/19", "Carrollton - Full"],
            grid.Exceptions
        );
    }

    [Fact]
    public void A_one_day_grid_speaks_only_for_same_day()
    {
        var grid = InstallAvailability.Build([Day(Friday, "Carrollton", 4, 4)], [], Dates(Friday, 1), Friday, region: "Carrollton");
        Assert.Equal(["All areas have same day availability."], grid.Exceptions);
    }

    [Fact]
    public void A_grid_not_starting_today_names_its_dates()
    {
        var grid = InstallAvailability.Build([Day(Friday, "Carrollton", 4, 4), Day(Saturday, "Carrollton", 4, 4)], [], Dates(Friday, 2), Friday.AddDays(-3), region: "Carrollton");
        Assert.Equal(["All areas have availability on Fri 10/16/Sat 10/17."], grid.Exceptions);
    }

    [Fact]
    public void An_unassigned_job_uses_the_window_it_is_scheduled_in()
    {
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 8, 10, 13, 15, 17)], [Unassigned(Friday, "Carrollton", "08:30", "09:30")]);
        Assert.Equal((4, 5), (cell.Free, cell.Bookable));
    }

    [Fact]
    public void A_job_scheduled_across_two_windows_uses_both()
    {
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 8, 10, 13, 15, 17)], [Unassigned(Friday, "Carrollton", "09:00", "11:00")]);
        Assert.Equal(3, cell.Free);
    }

    [Fact]
    public void More_jobs_than_free_windows_floor_at_zero_and_read_full()
    {
        var jobs = Enumerable.Range(1, 3).Select(i => Unassigned(Friday, "Carrollton", "08:00", "09:00", $"u{i}"));
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 8)], jobs);
        Assert.Equal((0, 5, InstallAvailability.Full), (cell.Free, cell.Bookable, cell.Status));
    }

    [Theory]
    [InlineData("19:00", "20:00")]
    [InlineData("06:00", "08:00")]
    public void A_job_outside_every_booking_window_uses_nothing(string start, string end)
    {
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 8, 10, 13, 15, 17)], [Unassigned(Friday, "Carrollton", start, end)]);
        Assert.Equal(5, cell.Free);
    }

    [Fact]
    public void A_sunday_job_uses_nothing_and_the_day_stays_closed()
    {
        var cell = Placed([Windowed(Sunday, "Carrollton", "a", 0)], [Unassigned(Sunday, "Carrollton", "09:00", "11:00")], Sunday);
        Assert.Equal((0, 0, InstallAvailability.Closed), (cell.Free, cell.Bookable, cell.Status));
    }

    [Fact]
    public void A_window_that_is_not_free_cannot_be_used()
    {
        // The 8 and 10 windows are past the lead time or booked, so the tech has only 13 and 15 free.
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 13, 15)], [Unassigned(Friday, "Carrollton", "08:30", "09:30")]);
        Assert.Equal(2, cell.Free);
    }

    [Fact]
    public void A_repeated_row_counts_once()
    {
        var job = Unassigned(Friday, "Carrollton", "08:30", "09:30");
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 8, 10, 13)], [job, job with { }]);
        Assert.Equal(2, cell.Free);
    }

    [Fact]
    public void A_job_never_uses_another_areas_tech_or_another_days_window()
    {
        var grid = InstallAvailability.Build(
            [
                Windowed(Friday, "Columbia Core", "a", 5, 8, 10),
                Windowed(Friday, "Carrollton", "b", 5, 8, 10),
                Windowed(Saturday, "Carrollton", "c", 4, 8, 10),
            ],
            [Unassigned(Friday, "Carrollton", "08:30", "09:30"), Unassigned(Saturday, "Springfield Area", "08:30", "09:30", "u2")],
            Dates(Friday, 2),
            Friday
        );
        Assert.Equal(1, Row(grid, "Carrollton").Days[0].Free);
        Assert.Equal(2, Row(grid, "Carrollton").Days[1].Free);
        Assert.Equal(2, Row(grid, "Central MO").Days[0].Free);
    }

    [Fact]
    public void A_job_uses_a_tech_in_any_territory_of_its_area()
    {
        var grid = InstallAvailability.Build(
            [Windowed(Friday, "Jefferson City Area", "a", 5, 8)],
            [Unassigned(Friday, "Columbia Core", "08:30", "09:30")],
            Dates(Friday, 1),
            Friday
        );
        Assert.Equal(0, Row(grid, "Central MO").Days[0].Free);
    }

    [Fact]
    public void A_blank_region_uses_nothing()
    {
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 8)], [Unassigned(Friday, "", "08:30", "09:30")]);
        Assert.Equal(1, cell.Free);
    }

    [Fact]
    public void A_two_window_job_uses_the_one_window_that_is_free()
    {
        var cell = Placed([Windowed(Friday, "Carrollton", "a", 5, 10, 13)], [Unassigned(Friday, "Carrollton", "09:00", "11:00")]);
        Assert.Equal(1, cell.Free);
    }

    [Fact]
    public void One_job_uses_one_tech_not_two()
    {
        // a has the 8 window free and b the 10: the job takes a's, not both.
        var cell = Placed(
            [Windowed(Friday, "Carrollton", "a", 5, 8), Windowed(Friday, "Carrollton", "b", 5, 10)],
            [Unassigned(Friday, "Carrollton", "09:00", "11:00")]
        );
        Assert.Equal(1, cell.Free);
    }

    [Fact]
    public void The_longest_job_is_placed_first_whatever_the_input_order()
    {
        // Placing the short job first would put it on a and leave the long job only one of its two windows.
        TechDay[] techs = [Windowed(Friday, "Carrollton", "a", 5, 8, 10), Windowed(Friday, "Carrollton", "b", 5, 8, 13, 15)];
        Block[] jobs = [Unassigned(Friday, "Carrollton", "08:30", "09:30", "short"), Unassigned(Friday, "Carrollton", "09:00", "11:00", "long")];
        Assert.Equal(2, Placed(techs, jobs).Free);
        Assert.Equal(2, Placed(techs, jobs.Reverse()).Free);
    }

    [Fact]
    public void A_region_filter_places_only_that_regions_work()
    {
        TechDay[] techs = [Windowed(Friday, "Carrollton", "a", 5, 8, 10), Windowed(Friday, "Lebanon-Rolla", "b", 5, 8, 10)];
        Block[] carrollton = [Unassigned(Friday, "Carrollton", "08:30", "09:30")];
        Assert.Equal(1, Placed(techs, carrollton).Free);
        Assert.Equal(2, Placed(techs, carrollton, region: "Lebanon-Rolla").Free);
    }

    [Fact]
    public void The_total_sums_the_cells_after_placement()
    {
        var row = Row(
            InstallAvailability.Build(
                [Windowed(Friday, "Carrollton", "a", 5, 8, 10), Windowed(Saturday, "Carrollton", "a", 4, 8)],
                [Unassigned(Friday, "Carrollton", "08:30", "09:30"), Unassigned(Saturday, "Carrollton", "08:30", "09:30", "u2")],
                Dates(Friday, 2),
                Friday
            ),
            "Carrollton"
        );
        Assert.Equal((1, 0, 9, 1), (row.Days[0].Free, row.Days[1].Free, row.Total.Bookable, row.Total.Free));
    }

    static List<DateOnly> WorkDates(DateOnly start) => [.. Dates(start, Availability.ExportDays).Where(d => d.DayOfWeek != DayOfWeek.Sunday)];

    [Fact]
    public void Weeks_split_the_grid_every_seven_days_from_the_start_with_their_own_totals()
    {
        var dates = WorkDates(Friday);
        var week2 = Friday.AddDays(7);
        // Carrollton is full in week 1 and open in week 2; Columbia Core works only week 1.
        var techs = dates
            .Select(d => Day(d, "Carrollton", d < week2 ? 0 : 4, 4))
            .Concat(dates.Where(d => d < week2).Select(d => Day(d, "Columbia Core", 2, 4, "t2")))
            .ToList();
        var grid = InstallAvailability.Build(techs, [], dates, Friday);

        var weeks = InstallAvailability.Weeks(grid, Friday);

        Assert.Equal([Friday, week2, Friday.AddDays(14)], weeks.Select(w => w.Start));
        Assert.Equal([6, 6, 6], weeks.Select(w => w.Days.Count));
        Assert.Equal(dates.Take(6), weeks[0].Days);
        Assert.Equal(dates.Skip(6).Take(6), weeks[1].Days);
        Assert.All(weeks, w => Assert.Equal(grid.Rows.Select(r => r.Area), w.Rows.Select(r => r.Area)));
        Assert.All(weeks, w => Assert.All(w.Rows, r => Assert.Equal(w.Days.Count, r.Days.Count)));
        var carrollton = weeks.Select(w => w.Rows.Single(r => r.Area == "Carrollton").Total).ToList();
        Assert.Equal((0, 24, InstallAvailability.Full), (carrollton[0].Free, carrollton[0].Bookable, carrollton[0].Status));
        Assert.Equal((24, 24), (carrollton[1].Free, carrollton[1].Bookable));
        var central = weeks.Select(w => w.Rows.Single(r => r.Area == "Central MO").Total).ToList();
        Assert.Equal((12, 24), (central[0].Free, central[0].Bookable));
        Assert.Equal(InstallAvailability.Closed, central[1].Status);
        Assert.Equal(grid.Rows.Single(r => r.Area == "Carrollton").Days.Take(6), weeks[0].Rows.Single(r => r.Area == "Carrollton").Days);
    }

    [Fact]
    public void Weeks_count_from_the_start_even_when_it_is_a_missing_sunday()
    {
        var dates = WorkDates(Sunday);
        var grid = InstallAvailability.Build([Day(Monday, "Carrollton", 1, 4)], [], dates, Sunday);

        var weeks = InstallAvailability.Weeks(grid, Sunday);

        Assert.Equal([Sunday, Sunday.AddDays(7), Sunday.AddDays(14)], weeks.Select(w => w.Start));
        Assert.Equal(Monday, weeks[0].Days[0]);
        Assert.Equal(Sunday.AddDays(8), weeks[1].Days[0]);
        Assert.Equal(Sunday.AddDays(15), weeks[2].Days[0]);
        Assert.Equal(grid.Days.Count, weeks.Sum(w => w.Days.Count));
    }

    [Fact]
    public void Weeks_of_a_grid_without_areas_have_days_and_no_rows()
    {
        var weeks = InstallAvailability.Weeks(InstallAvailability.Build([], [], Dates(Friday, 8), Friday), Friday);
        Assert.Equal([7, 1], weeks.Select(w => w.Days.Count));
        Assert.All(weeks, w => Assert.Empty(w.Rows));
    }
}
