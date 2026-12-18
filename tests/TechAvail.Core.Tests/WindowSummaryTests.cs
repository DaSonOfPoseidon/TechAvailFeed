using TechAvail.Core.Parsing;

namespace TechAvail.Core.Tests;

public class WindowSummaryTests
{
    static readonly DateOnly Thursday = new(2026, 10, 22);
    static readonly DateOnly Sunday = new(2026, 10, 25);
    static readonly DateTime Early = new(2026, 10, 22, 6, 0, 0);

    static DateTime At(DateOnly day, string hhmm) => day.ToDateTime(TimeOnly.Parse(hhmm));

    static Block B(string kind, string start, string end, string tech = "t1", string region = "Carrollton", string skills = "INS", DateOnly? day = null, string? secondary = null) =>
        new()
        {
            Kind = kind,
            WorkDate = day ?? Thursday,
            TechId = tech,
            TechName = tech.ToUpperInvariant(),
            StartsAt = At(day ?? Thursday, start),
            EndsAt = At(day ?? Thursday, end),
            RefId = $"{kind}-{tech}-{start}",
            Status = "A",
            Region = region,
            Skills = skills,
            SecondaryRegions = secondary,
        };

    static List<WindowRow> Summary(List<Block> blocks, DateTime? now = null, DateOnly? day = null, string? region = null)
    {
        var date = day ?? Thursday;
        var days = Availability.TechDays(blocks, now ?? Early, date, date);
        var demand = blocks.Where(b => b.Kind.EndsWith("_unassigned", StringComparison.Ordinal)).ToList();
        return WindowSummary.Build(days, demand, [date], now ?? Early, region: region, closedDates: Availability.ClosedDates(days));
    }

    static WindowRow Row(List<WindowRow> rows, string area, string hhmm) => rows.Single(r => r.Area == area && r.Window == At(r.Date, hhmm));

    [Fact]
    public void A_tech_free_all_morning_is_available_in_both_morning_windows()
    {
        var rows = Summary([B("shift", "08:00", "12:00")]);
        Assert.Equal([At(Thursday, "08:00"), At(Thursday, "10:00")], rows.Select(r => r.Window));
        Assert.All(rows, r => Assert.Equal((1, 0, 1), (r.Available, r.Unassigned, r.Net)));
    }

    static Block Off(string tech, string region = "Carrollton") => B("time_off", "00:00", "23:59", tech, region, "");

    [Fact]
    public void A_closed_day_has_no_rows_for_techs_who_are_off()
    {
        var rows = Summary([B("shift", "08:00", "17:00"), B("shift", "08:00", "17:00", "t2", "Columbia Core"), Off("t1"), Off("t2")]);
        Assert.Empty(rows);
    }

    [Fact]
    public void An_unassigned_job_on_a_closed_day_still_gets_its_row()
    {
        var rows = Summary([B("shift", "08:00", "17:00"), Off("t1"), B("job_unassigned", "08:00", "10:00", tech: "")]);
        var row = Assert.Single(rows);
        Assert.Equal((At(Thursday, "08:00"), 0, 1, -1), (row.Window, row.Available, row.Unassigned, row.Net));
    }

    [Fact]
    public void A_tech_working_on_a_closed_day_keeps_their_rows_and_the_others_add_none()
    {
        List<Block> blocks = [B("shift", "08:00", "17:00", "worker", "Columbia Core")];
        for (var i = 0; i < 9; i++)
            blocks.AddRange([B("shift", "08:00", "17:00", $"off{i}"), Off($"off{i}")]);
        var rows = Summary(blocks);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(("Central MO", 1), (r.Area, r.Available)));
    }

    [Fact]
    public void A_tech_off_on_a_normal_day_still_counts_as_scheduled()
    {
        var rows = Summary([B("shift", "08:00", "17:00"), Off("t1"), B("shift", "08:00", "17:00", "t2", "Columbia Core")]);
        Assert.Contains(rows, r => r.Area == "Carrollton" && r.Available == 0);
    }

    [Fact]
    public void Unassigned_work_takes_the_first_window_it_overlaps()
    {
        var rows = Summary([B("shift", "08:00", "12:00"), B("job_unassigned", "09:00", "11:00", tech: "")]);
        Assert.Equal((1, 1, 0), (Row(rows, "Carrollton", "08:00").Available, Row(rows, "Carrollton", "08:00").Unassigned, Row(rows, "Carrollton", "08:00").Net));
        Assert.Equal(1, Row(rows, "Carrollton", "10:00").Net);
    }

    [Fact]
    public void A_scheduled_tech_with_no_free_time_still_gets_a_row()
    {
        var rows = Summary([B("shift", "08:00", "10:00"), B("job", "08:00", "10:00")]);
        Assert.Equal((0, 0), (Row(rows, "Carrollton", "08:00").Available, Row(rows, "Carrollton", "08:00").Net));
    }

    [Fact]
    public void Unassigned_work_with_no_tech_gets_a_row()
    {
        var rows = Summary([B("job_unassigned", "13:00", "15:00", tech: "", region: "Lebanon-Rolla")]);
        Assert.Equal((0, 1, -1), (Row(rows, "Lebanon-Rolla", "13:00").Available, Row(rows, "Lebanon-Rolla", "13:00").Unassigned, Row(rows, "Lebanon-Rolla", "13:00").Net));
    }

    [Fact]
    public void A_window_that_has_started_gets_no_row()
    {
        var rows = Summary([B("shift", "08:00", "12:00")], now: At(Thursday, "09:00"));
        Assert.Equal([At(Thursday, "10:00")], rows.Select(r => r.Window));
    }

    [Fact]
    public void An_mdu_tech_with_a_free_hour_marks_the_window()
    {
        var rows = Summary([B("shift", "08:00", "12:00", "a", skills: "MDU"), B("shift", "13:00", "17:00", "b")]);
        Assert.True(Row(rows, "Carrollton", "08:00").Mdu);
        Assert.True(Row(rows, "Carrollton", "10:00").Mdu);
        Assert.False(Row(rows, "Carrollton", "13:00").Mdu);
    }

    [Fact]
    public void An_mdu_hour_before_the_first_window_doesnt_mark_it()
    {
        var rows = Summary([B("shift", "07:00", "08:00", "a", skills: "MDU"), B("shift", "08:00", "10:00", "b")]);
        Assert.False(Row(rows, "Carrollton", "08:00").Mdu);
    }

    [Fact]
    public void A_repeated_unassigned_row_is_one_piece_of_work()
    {
        var job = B("job_unassigned", "08:00", "10:00", tech: "");
        var rows = Summary([B("shift", "08:00", "10:00", "a"), B("shift", "08:00", "10:00", "b"), job, job]);
        Assert.Equal(1, Row(rows, "Carrollton", "08:00").Net);
    }

    [Fact]
    public void An_mdu_slot_starting_off_the_hour_still_fits_an_hour_in_the_window()
    {
        var rows = Summary([B("shift", "07:45", "09:00", "a", skills: "MDU"), B("shift", "08:00", "10:00", "b")]);
        Assert.True(Row(rows, "Carrollton", "08:00").Mdu);
    }

    [Fact]
    public void Unassigned_work_in_a_started_window_gets_no_row()
    {
        var rows = Summary([B("job_unassigned", "08:00", "10:00", tech: "")], now: At(Thursday, "09:00"));
        Assert.Empty(rows);
    }

    [Fact]
    public void Territories_roll_up_into_the_vps_areas()
    {
        var rows = Summary([B("shift", "08:00", "10:00", "a", "Columbia Core"), B("shift", "08:00", "10:00", "b", "Jefferson City Area")]);
        Assert.Equal(2, Row(rows, "Central MO", "08:00").Available);
    }

    [Fact]
    public void A_sunday_has_no_install_windows() =>
        Assert.Empty(Summary([B("shift", "08:00", "17:00", day: Sunday)], day: Sunday));

    [Fact]
    public void A_tc_sunday_uses_the_weekday_windows()
    {
        var days = Availability.TechDays([B("shift_tc", "08:00", "17:00", day: Sunday)], Early, Sunday, Sunday, "tc");
        var rows = WindowSummary.Build(days, [], [Sunday], Early, "tc");
        Assert.Equal(["08:00", "10:00", "13:00", "15:00"], rows.Select(r => r.Window.ToString("HH:mm")));
    }

    // A tech free 8-12 (both morning windows). A booked tech has a job over the same hours, so the area still gets rows.
    static Block[] Free(string id, string region, string? secondary = null) => [B("shift", "08:00", "12:00", id, region, secondary: secondary)];

    static Block[] Booked(string id, string region) => [B("shift", "08:00", "12:00", id, region), B("job", "08:00", "12:00", id, region)];

    static List<Block> All(params Block[][] groups) => [.. groups.SelectMany(g => g)];

    [Fact]
    public void A_deficit_row_counts_a_secondary_tech_from_a_home_with_spare()
    {
        var rows = Summary(All(Booked("n1", "North"), Free("s1", "South", "North"), Free("s2", "South")));
        var north = Row(rows, "North", "08:00");
        var south = Row(rows, "South", "08:00");
        Assert.Equal((0, 1, 1), (north.Available, north.Secondary, north.Net));
        Assert.Equal((2, 1, 1), (south.Available, south.Lent, south.Net));
        Assert.Equal(1, Row(rows, "North", "10:00").Net);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(18, 0, 0)]
    public void Nothing_is_lent_on_a_closed_date(int techsOff, int secondary, int lent)
    {
        List<Block> blocks = All(Free("s1", "South", "North"), Free("s2", "South"), [B("job_unassigned", "08:00", "10:00", tech: "", region: "North")]);
        for (var i = 0; i < techsOff; i++)
            blocks.AddRange([B("shift", "08:00", "17:00", $"off{i}"), Off($"off{i}")]);
        var rows = Summary(blocks);
        Assert.Equal((secondary, lent), (Row(rows, "North", "08:00").Secondary, Row(rows, "South", "08:00").Lent));
    }

    [Fact]
    public void A_home_row_with_net_one_lends_nothing()
    {
        var rows = Summary(All(Booked("n1", "North"), Free("s1", "South", "North")));
        var north = Row(rows, "North", "08:00");
        Assert.Equal((0, 0, 0), (north.Secondary, north.Net, north.Lent));
        Assert.Equal((1, 0), (Row(rows, "South", "08:00").Net, Row(rows, "South", "08:00").Lent));
    }

    [Fact]
    public void A_row_with_net_above_zero_borrows_nothing()
    {
        var rows = Summary(All(Free("n1", "North"), Free("s1", "South", "North"), Free("s2", "South", "North")));
        Assert.All(rows.Where(r => r.Area == "North"), r => Assert.Equal((0, 1), (r.Secondary, r.Net)));
        Assert.All(rows.Where(r => r.Area == "South"), r => Assert.Equal((0, 2), (r.Lent, r.Net)));
    }

    [Fact]
    public void More_unassigned_work_than_techs_borrows_every_tech_the_lenders_can_give()
    {
        var rows = Summary(
            All(
                Free("n1", "North"),
                [B("job_unassigned", "08:00", "10:00", "", "North"), B("job_unassigned", "08:30", "09:30", "", "North")],
                Free("s1", "South", "North"),
                Free("s2", "South", "North"),
                Free("s3", "South", "North")
            )
        );
        var north = Row(rows, "North", "08:00");
        Assert.Equal((1, 2, 2, 1), (north.Available, north.Unassigned, north.Secondary, north.Net));
        // South keeps one tech: its net stays above zero.
        Assert.Equal((2, 1), (Row(rows, "South", "08:00").Lent, Row(rows, "South", "08:00").Net));
    }

    [Fact]
    public void A_tech_lends_to_one_area_and_borrowers_go_in_area_name_order()
    {
        var rows = Summary(All(Booked("n1", "North"), Booked("o1", "Oak"), Free("s1", "South", "Oak;North"), Free("s2", "South")));
        var north = Row(rows, "North", "08:00");
        var oak = Row(rows, "Oak", "08:00");
        Assert.Equal((1, 1), (north.Secondary, north.Net));
        // s1 is spent: Oak gets nothing, so it reads FULL.
        Assert.Equal((0, 0), (oak.Secondary, oak.Net));
    }

    [Fact]
    public void A_tech_only_lends_in_a_window_it_is_free_in()
    {
        var rows = Summary(All(Booked("n1", "North"), [B("shift", "08:00", "10:00", "s1", "South", secondary: "North")], Free("s2", "South")));
        Assert.Equal(1, Row(rows, "North", "08:00").Secondary);
        Assert.Equal(0, Row(rows, "North", "10:00").Secondary);
    }

    [Fact]
    public void A_window_lent_to_an_area_with_no_row_would_show_nowhere()
    {
        var rows = Summary(All(Free("s1", "South", "Nowhere"), Free("s2", "South")));
        Assert.DoesNotContain(rows, r => r.Area == "Nowhere");
        Assert.All(rows, r => Assert.Equal((0, 0), (r.Lent, r.Secondary)));
    }

    [Fact]
    public void A_secondary_region_inside_a_group_lends_to_the_whole_area()
    {
        var rows = Summary(All(Booked("c1", "Columbia Core"), Free("s1", "South", "Jefferson City Area"), Free("s2", "South")));
        Assert.Equal(1, Row(rows, "Central MO", "08:00").Secondary);
    }

    [Fact]
    public void A_region_filter_shows_one_area_but_lends_from_every_area()
    {
        var blocks = All(Booked("n1", "North"), Free("s1", "South", "North"), Free("s2", "South"));
        var filtered = Summary(blocks, region: "North");
        Assert.All(filtered, r => Assert.Equal("North", r.Area));
        Assert.Equal(Summary(blocks).Where(r => r.Area == "North"), filtered);
        Assert.Equal(1, Row(filtered, "North", "08:00").Secondary);
    }

    [Fact]
    public void A_territory_filter_inside_a_group_trims_the_shown_area_to_it()
    {
        var rows = Summary(All(Free("c1", "Columbia Core"), Free("j1", "Jefferson City Area")), region: "Columbia Core");
        Assert.Equal(1, Row(rows, "Central MO", "08:00").Available);
    }

    [Fact]
    public void Techs_without_secondary_regions_leave_every_row_as_it_was()
    {
        var rows = Summary(All(Booked("n1", "North"), Free("s1", "South"), Free("s2", "South")));
        Assert.All(rows, r => Assert.Equal((0, 0), (r.Secondary, r.Lent)));
        Assert.Equal(0, Row(rows, "North", "08:00").Net);
    }

    [Fact]
    public void A_tc_sunday_lends_on_the_weekday_windows()
    {
        var days = Availability.TechDays(
            [
                B("shift_tc", "08:00", "10:00", "n1", "North", day: Sunday),
                B("ticket", "08:00", "10:00", "n1", "North", day: Sunday),
                B("shift_tc", "08:00", "10:00", "s1", "South", day: Sunday, secondary: "North"),
                B("shift_tc", "08:00", "10:00", "s2", "South", day: Sunday),
            ],
            Early,
            Sunday,
            Sunday,
            "tc"
        );
        var rows = WindowSummary.Build(days, [], [Sunday], Early, "tc");
        Assert.Equal((1, 1), (Row(rows, "North", "08:00").Secondary, Row(rows, "North", "08:00").Net));
    }

    [Fact]
    public void An_mdu_tech_moves_its_opening_with_the_loan()
    {
        var rows = Summary(
            All(
                Booked("n1", "North"),
                [B("shift", "08:00", "12:00", "s1", "South", skills: "MDU", secondary: "North")],
                Free("s2", "South")
            )
        );
        Assert.True(Row(rows, "North", "08:00").Mdu);
        Assert.False(Row(rows, "South", "08:00").Mdu);
    }

    [Fact]
    public void A_lender_keeps_the_mdu_opening_of_a_tech_it_still_has()
    {
        var rows = Summary(
            All(
                Booked("n1", "North"),
                Free("s1", "South", "North"),
                [B("shift", "08:00", "12:00", "s2", "South", skills: "MDU")],
                Free("s3", "South")
            )
        );
        Assert.False(Row(rows, "North", "08:00").Mdu);
        Assert.True(Row(rows, "South", "08:00").Mdu);
    }

    static TechDay Shift(DateOnly day) => Availability.TechDays([B("shift", "08:00", "17:00", day: day)], Early, day, day).Single();

    [Fact]
    public void Export_dates_span_21_days_without_an_empty_sunday()
    {
        var dates = Availability.ExportDates(Thursday, [Shift(Thursday)]);
        Assert.Equal(Availability.ExportDays - 3, dates.Count);
        Assert.Equal(Thursday, dates[0]);
        Assert.Equal(Thursday.AddDays(Availability.ExportDays - 1), dates[^1]);
        Assert.DoesNotContain(dates, d => d.DayOfWeek == DayOfWeek.Sunday);
    }

    [Fact]
    public void Export_dates_skip_a_sunday_everyone_has_off()
    {
        var off = Availability.TechDays([B("shift", "08:00", "17:00", day: Sunday), B("time_off", "00:00", "23:59", day: Sunday)], Early, Sunday, Sunday).Single();
        Assert.DoesNotContain(Sunday, Availability.ExportDates(Thursday, [off]));
    }

    [Fact]
    public void Export_dates_keep_a_sunday_someone_works()
    {
        var dates = Availability.ExportDates(Thursday, [Shift(Thursday), Shift(Sunday)]);
        Assert.Contains(Sunday, dates);
        Assert.Equal(Availability.ExportDays - 2, dates.Count);
        Assert.Equal(Thursday.AddDays(Availability.ExportDays - 1), dates[^1]);
    }
}
