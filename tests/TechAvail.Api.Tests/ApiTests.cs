using System.Net;
using System.Text.Json.Nodes;
using TechAvail.Core;
using TechAvail.Core.Parsing;
using TechAvail.Data;
using TechAvail.Data.Tests;

namespace TechAvail.Api.Tests;

public class ApiTests
{
    static readonly DateOnly Day = new(2026, 10, 6);
    static readonly DateTimeOffset Now = new(2026, 10, 6, 12, 0, 0, TimeSpan.Zero); // 07:00 in Chicago
    static readonly DateTimeOffset Generated = new(2026, 10, 6, 11, 5, 0, TimeSpan.Zero); // 06:05: the morning plan

    static Block B(string kind, string start, string end, string tech = "a", string region = "", string skills = "", string reference = "", string status = "A") =>
        new()
        {
            Kind = kind,
            WorkDate = Day,
            TechId = tech,
            TechName = tech.ToUpperInvariant(),
            StartsAt = Day.ToDateTime(TimeOnly.Parse(start)),
            EndsAt = Day.ToDateTime(TimeOnly.Parse(end)),
            RefId = reference,
            Status = status,
            Department = "FIELD",
            Region = region,
            Skills = skills,
            TaskType = kind == "job" ? "3" : "",
        };

    static readonly Block[] Blocks =
    [
        B("shift", "08:00", "17:00", "a", "North", "INS, RECO"),
        B("shift", "08:00", "17:00", "b", "South", "INS"),
        B("job", "08:00", "10:00", "a", reference: "j1"),
        B("job_unassigned", "09:00", "11:00", "", "North", reference: "u1"),
    ];

    sealed class Api : IDisposable
    {
        readonly TestDatabase db = new();
        readonly ApiFactory factory;
        public HttpClient Client { get; }

        public Api(Block[] blocks, string apiKey = "", bool exact = false)
        {
            if (blocks.Length > 0)
            {
                var feed = new ParsedFeed { Sha256 = "x", Format = "blocks", GeneratedAt = Generated };
                feed.Blocks.AddRange(blocks);
                new FeedStore(db.ConnectionString).Save("<1>", "email", null, null, null, Generated, feed);
            }
            factory = new ApiFactory(db, Now, apiKey, exact);
            Client = factory.CreateClient();
        }

        public async Task<JsonNode> Get(string path) => JsonNode.Parse(await Client.GetStringAsync(path))!;

        public async Task<HttpStatusCode> Status(string path) => (await Client.GetAsync(path)).StatusCode;

        public void Dispose()
        {
            factory.Dispose();
            db.Dispose();
        }
    }

    static List<string?> Strings(JsonNode? array, string key) => [.. array!.AsArray().Select(n => n![key]!.GetValue<string>())];

    [DbFact]
    public async Task Health_reports_snapshot_age_without_auth()
    {
        using var api = new Api(Blocks, apiKey: "secret");
        var body = await api.Get("/health");
        Assert.True(body["ok"]!.GetValue<bool>());
        Assert.Equal(55, body["snapshot"]!["age_min"]!.GetValue<double>());
        Assert.True(body["snapshot"]!["stale"]!.GetValue<bool>());
    }

    [DbFact]
    public async Task Api_key_is_required_when_set()
    {
        using var api = new Api(Blocks, apiKey: "secret");
        Assert.Equal(HttpStatusCode.Unauthorized, await api.Status("/api/v1/filters"));
        api.Client.DefaultRequestHeaders.Add("X-API-Key", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, await api.Status("/api/v1/filters"));
        api.Client.DefaultRequestHeaders.Remove("X-API-Key");
        api.Client.DefaultRequestHeaders.Add("X-API-Key", "secret");
        Assert.Equal(HttpStatusCode.OK, await api.Status("/api/v1/filters"));
    }

    [DbFact]
    public async Task Not_found_before_the_first_snapshot()
    {
        using var api = new Api([]);
        Assert.Equal(HttpStatusCode.NotFound, await api.Status("/api/v1/calendar"));
        Assert.Null((await api.Get("/health"))["snapshot"]);
    }

    [DbFact]
    public async Task Filters()
    {
        using var api = new Api(Blocks);
        var body = await api.Get("/api/v1/filters");
        Assert.Equal(["North", "South"], body["regions"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["North", "South"], body["areas"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["INS", "RECO"], body["skills"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["a", "b"], Strings(body["techs"], "tech_id"));
        Assert.Equal(TechAvail.Core.StatusUpdate.RegionNames, body["vp_regions"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [DbFact]
    public async Task Filters_offer_skills_only_unassigned_work_needs()
    {
        using var api = new Api([.. Blocks, B("job_unassigned", "09:00", "11:00", "", "North", "VIP", "u2")]);
        var body = await api.Get("/api/v1/filters");
        Assert.Equal(["INS", "RECO", "VIP"], body["skills"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [DbFact]
    public async Task Calendar_starts_today_in_local_time()
    {
        using var api = new Api(Blocks);
        var body = await api.Get("/api/v1/calendar?days=3");
        Assert.Equal(["2026-10-06", "2026-10-07", "2026-10-08"], Strings(body["days"], "date"));
        var today = body["days"]![0]!;
        Assert.Equal(2, today["totals"]!["techs_on"]!.GetValue<int>());
        Assert.Equal(1, today["totals"]!["unassigned_jobs"]!.GetValue<int>());
        Assert.Equal(1, today["totals"]!["unassigned"]!.GetValue<int>());
        Assert.Equal(["North", "South"], Strings(today["by_region"], "region"));
    }

    // Two Central MO territories, one STL Area territory and one the groups don't list.
    static readonly Block[] Territories =
    [
        B("shift", "08:00", "17:00", "a", "Columbia Core", "INS"),
        B("shift", "08:00", "12:00", "b", "Jefferson City Area", "INS"),
        B("shift", "08:00", "17:00", "c", "St Louis West", "INS"),
        B("shift", "08:00", "17:00", "d", "Carrollton", "INS"),
        B("job", "08:00", "10:00", "a", reference: "j1"),
        B("job", "08:00", "10:00", "b", reference: "j2"),
        B("job_unassigned", "09:00", "11:00", "", "Columbia Core", reference: "u1"),
        B("job_unassigned", "09:00", "11:00", "", "Jefferson City Area", reference: "u2"),
    ];

    static readonly string[] PerTerritory = ["Carrollton", "Columbia Core", "Jefferson City Area", "St Louis West"];
    static readonly string[] PerArea = ["Carrollton", "Central MO", "STL Area"];

    [DbFact]
    public async Task Calendar_groups_regions_into_areas_only_on_request()
    {
        using var api = new Api(Territories);
        var plain = await api.Get("/api/v1/calendar/2026-10-06");
        Assert.Equal(PerTerritory, Strings(plain["by_region"], "region"));

        var grouped = await api.Get("/api/v1/calendar/2026-10-06?regions=grouped");
        Assert.Equal(PerArea, Strings(grouped["by_region"], "region"));
        var central = grouped["by_region"]![1]!;
        Assert.Equal(2, central["techs_on"]!.GetValue<int>());
        Assert.Equal(2, central["jobs"]!.GetValue<int>());
        Assert.Equal(2, central["unassigned_jobs"]!.GetValue<int>());
        var rows = plain["by_region"]!.AsArray().Where(r => r!["region"]!.GetValue<string>() is "Columbia Core" or "Jefferson City Area").ToList();
        Assert.Equal(rows.Sum(r => r!["shift_h"]!.GetValue<double>()), central["shift_h"]!.GetValue<double>());
        // Utilization is booked / bookable over the group's summed slots, not an average of the territories' rates.
        var (booked, bookable) = (central["booked_slots"]!.GetValue<int>(), central["bookable_slots"]!.GetValue<int>());
        Assert.Equal(rows.Sum(r => r!["booked_slots"]!.GetValue<int>()), booked);
        Assert.Equal((2, 6), (booked, bookable));
        Assert.Equal(Math.Round((double)booked / bookable, 3), central["utilization"]!.GetValue<double>());
        Assert.NotEqual(Math.Round(rows.Average(r => r!["utilization"]!.GetValue<double>()), 3), central["utilization"]!.GetValue<double>());
        Assert.Equal(plain["totals"]!.ToJsonString(), grouped["totals"]!.ToJsonString());

        Assert.Equal(PerArea, Strings((await api.Get("/api/v1/calendar?days=1&regions=grouped"))["days"]![0]!["by_region"], "region"));
        Assert.Equal(PerTerritory, Strings((await api.Get("/api/v1/calendar?days=1"))["days"]![0]!["by_region"], "region"));
    }

    [DbFact]
    public async Task An_area_filter_takes_every_territory_in_it_and_a_territory_only_itself()
    {
        using var api = new Api(Territories);
        var central = await api.Get("/api/v1/calendar/2026-10-06?region=Central MO");
        Assert.Equal(["a", "b"], Strings(central["techs"], "tech_id"));
        Assert.Equal(["u1", "u2"], Strings(central["unassigned"], "ref_id"));
        Assert.Equal(["Columbia Core", "Jefferson City Area"], Strings(central["by_region"], "region"));

        var one = await api.Get("/api/v1/calendar/2026-10-06?region=Columbia Core");
        Assert.Equal(["a"], Strings(one["techs"], "tech_id"));
        Assert.Equal(["u1"], Strings(one["unassigned"], "ref_id"));

        var both = await api.Get("/api/v1/calendar/2026-10-06?region=Central MO&regions=grouped");
        Assert.Equal(["Central MO"], Strings(both["by_region"], "region"));
        Assert.Equal(["a", "b"], Strings(both["techs"], "tech_id"));

        Assert.Equal(["d"], Strings((await api.Get("/api/v1/calendar/2026-10-06?region=Carrollton"))["techs"], "tech_id"));
        Assert.Empty((await api.Get("/api/v1/calendar/2026-10-06?region=Nowhere"))["techs"]!.AsArray());
    }

    [DbFact]
    public async Task Capacity_kpis_roll_up_to_areas_and_filter_by_area()
    {
        using var api = new Api(Territories);
        var plain = await api.Get("/api/v1/kpis/capacity?days=1");
        Assert.Equal(PerTerritory, Strings(plain["by_region"], "region"));

        var grouped = await api.Get("/api/v1/kpis/capacity?days=1&regions=grouped");
        Assert.Equal(PerArea, Strings(grouped["by_region"], "region"));
        Assert.Equal(
            plain["by_region"]!.AsArray().Where(r => r!["region"]!.GetValue<string>() is "Columbia Core" or "Jefferson City Area").Sum(r => r!["shift_h"]!.GetValue<double>()),
            grouped["by_region"]![1]!["shift_h"]!.GetValue<double>()
        );
        Assert.Equal(2, grouped["by_region"]![1]!["jobs"]!.GetValue<int>());
        Assert.Equal(plain["series"]!.ToJsonString(), grouped["series"]!.ToJsonString());

        var central = await api.Get("/api/v1/kpis/capacity?days=1&region=Central MO");
        Assert.Equal(2, central["series"]![0]!["techs_on"]!.GetValue<int>());
        Assert.Equal(["Columbia Core", "Jefferson City Area"], Strings(central["by_region"], "region"));
    }

    [DbFact]
    public async Task Outcome_kpis_accept_the_grouped_view_and_an_area_filter()
    {
        using var api = new Api(Territories);
        Assert.Equal(HttpStatusCode.OK, await api.Status("/api/v1/kpis/outcomes?regions=grouped"));
        Assert.Equal(HttpStatusCode.OK, await api.Status("/api/v1/kpis/outcomes?region=Central MO&tech=a"));
        Assert.Equal(HttpStatusCode.OK, await api.Status("/api/v1/outcomes.xlsx?region=Central MO"));
    }

    [DbFact]
    public async Task Regions_other_than_grouped_are_rejected()
    {
        using var api = new Api(Territories);
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar?regions=bogus"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar/2026-10-06?regions=bogus"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/kpis/capacity?regions=bogus"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/kpis/outcomes?regions=bogus"));
    }

    [DbFact]
    public async Task Filters_list_the_areas_the_regions_roll_up_to()
    {
        using var api = new Api(Territories);
        var body = await api.Get("/api/v1/filters");
        Assert.Equal(PerTerritory, body["regions"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(PerArea, body["areas"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [DbFact]
    public async Task The_map_takes_an_area_filter()
    {
        using var api = new Api(
            [
                B("shift", "08:00", "17:00", "a", "Columbia Core"),
                B("shift", "08:00", "17:00", "b", "St Louis West"),
                Located(B("job", "08:00", "10:00", "a", reference: "j1"), 40.1, -100.1),
                Located(B("job", "08:00", "10:00", "b", reference: "j2"), 40.2, -100.2),
            ]
        );
        Assert.Equal(["j1"], Strings((await api.Get("/api/v1/map?region=Central MO"))["points"], "ref_id"));
        Assert.Equal(["j1"], Strings((await api.Get("/api/v1/map?region=Columbia Core"))["points"], "ref_id"));
        Assert.Equal(["j2"], Strings((await api.Get("/api/v1/map?region=STL Area"))["points"], "ref_id"));
        Assert.Empty((await api.Get("/api/v1/map?region=WKLS"))["points"]!.AsArray());
    }

    [DbFact]
    public async Task Calendar_rejects_too_long_a_range()
    {
        using var api = new Api(Blocks);
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar?days=400"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar?start=nope"));
    }

    [DbFact]
    public async Task A_range_running_past_the_last_date_is_rejected_not_a_500()
    {
        using var api = new Api(Blocks);
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar?start=9999-12-31"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar?start=9999-12-02&days=30"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/kpis/capacity?start=9999-12-31"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/map?start=9999-12-31"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar/9999-12-31"));
        Assert.NotEqual(HttpStatusCode.InternalServerError, await api.Status("/api/v1/kpis/outcomes?start=9999-12-01&end=9999-12-31"));
        Assert.NotEqual(HttpStatusCode.InternalServerError, await api.Status("/api/v1/outcomes.xlsx?start=9999-12-01&end=9999-12-31"));
        Assert.NotEqual(HttpStatusCode.InternalServerError, await api.Status("/api/v1/arrivals.xlsx?date=9999-12-31"));
        Assert.NotEqual(HttpStatusCode.InternalServerError, await api.Status("/api/v1/jeopardy.xlsx?date=9999-12-31"));
        Assert.Equal(HttpStatusCode.OK, await api.Status("/api/v1/calendar?start=9999-12-30&days=1"));
    }

    // Central MO's one tech is booked solid and STL Area's is all free and lists Columbia Core, so it lends 3 of its 4 windows.
    static readonly Block[] Lending =
    [
        B("shift", "08:00", "17:00", "a", "Columbia Core", "INS, RECO"),
        B("job", "08:00", "12:00", "a", reference: "j1"),
        B("job", "13:00", "17:00", "a", reference: "j2"),
        B("shift", "08:00", "17:00", "b", "St Louis West", "INS") with { SecondaryRegions = "Columbia Core" },
    ];

    static int SecondarySlots(JsonNode body, string region) =>
        body["by_region"]!.AsArray().Single(r => r!["region"]!.GetValue<string>() == region)!["secondary_slots"]!.GetValue<int>();

    [DbFact]
    public async Task Calendar_rows_show_the_windows_they_borrow_from_secondary_techs()
    {
        using var api = new Api(Lending);
        var grouped = await api.Get("/api/v1/calendar/2026-10-06?regions=grouped");
        Assert.Equal((3, 0), (SecondarySlots(grouped, "Central MO"), SecondarySlots(grouped, "STL Area")));
        // A window shows once: STL Area gave 3 of its 4 away, and Central MO shows them as +3. The day's total is unchanged.
        Assert.Equal(1, grouped["by_region"]!.AsArray().Single(r => r!["region"]!.GetValue<string>() == "STL Area")!["free_slots"]!.GetValue<int>());
        Assert.Equal(0, grouped["by_region"]!.AsArray().Single(r => r!["region"]!.GetValue<string>() == "Central MO")!["free_slots"]!.GetValue<int>());
        Assert.Equal(4, grouped["totals"]!["free_slots"]!.GetValue<int>());
        var week = await api.Get("/api/v1/calendar?days=2&regions=grouped");
        Assert.Equal(3, SecondarySlots(week["days"]![0]!, "Central MO"));
        // Ungrouped, the territories are the cells: Columbia Core borrows from St Louis West all the same.
        Assert.Equal(3, SecondarySlots(await api.Get("/api/v1/calendar/2026-10-06"), "Columbia Core"));
    }

    // The filter picks the rows shown, but the techs that lend come from every region.
    [DbFact]
    public async Task A_calendar_filter_still_borrows_from_other_regions()
    {
        using var api = new Api(Lending);
        var area = await api.Get("/api/v1/calendar/2026-10-06?regions=grouped&region=Central MO");
        Assert.Equal(3, SecondarySlots(area, "Central MO"));
        Assert.Equal(["Central MO"], Strings(area["by_region"], "region"));
        Assert.Equal(3, SecondarySlots(await api.Get("/api/v1/calendar/2026-10-06?region=Columbia Core"), "Columbia Core"));
        Assert.Equal(0, SecondarySlots(await api.Get("/api/v1/calendar/2026-10-06?region=St Louis West"), "St Louis West"));
        // A skill the lender lacks takes it out of the pool; one it has leaves it in.
        Assert.Equal(3, SecondarySlots(await api.Get("/api/v1/calendar/2026-10-06?region=Columbia Core&skill=INS"), "Columbia Core"));
        Assert.Equal(0, SecondarySlots(await api.Get("/api/v1/calendar/2026-10-06?region=Columbia Core&skill=RECO"), "Columbia Core"));
    }

    // A lender names the territory by its current name, so the row does too.
    [DbFact]
    public async Task A_territory_under_its_old_name_borrows_on_its_current_row()
    {
        Block[] renamed =
        [
            B("shift", "08:00", "17:00", "a", "Lamar-Webb City", "INS"),
            B("job", "08:00", "12:00", "a", reference: "j1"),
            B("job", "13:00", "17:00", "a", reference: "j2"),
            B("shift", "08:00", "17:00", "b", "St Louis West", "INS") with { SecondaryRegions = "Lamar-Webb City" },
        ];
        using var api = new Api(renamed);
        var body = await api.Get("/api/v1/calendar/2026-10-06");
        Assert.Equal(["Nevada-Lamar", "St Louis West"], Strings(body["by_region"], "region"));
        Assert.Equal(3, SecondarySlots(body, "Nevada-Lamar"));
    }

    [DbFact]
    public async Task The_tc_calendar_borrows_nothing()
    {
        // The same shape on trouble-call shifts: a booked solid, and d free and listing a's region.
        Block[] tc =
        [
            B("shift_tc", "08:00", "17:00", "c", "Columbia Core", "INS"),
            B("ticket", "08:00", "12:00", "c", reference: "t1"),
            B("ticket", "13:00", "17:00", "c", reference: "t2"),
            B("shift_tc", "08:00", "17:00", "d", "St Louis West", "INS") with { SecondaryRegions = "Columbia Core" },
        ];
        using var api = new Api([.. Lending, .. tc]);
        var install = await api.Get("/api/v1/calendar/2026-10-06");
        Assert.Equal(3, SecondarySlots(install, "Columbia Core"));
        var calendar = await api.Get("/api/v1/calendar/2026-10-06?calendar=tc");
        Assert.Equal(["Columbia Core", "St Louis West"], Strings(calendar["by_region"], "region"));
        Assert.All(calendar["by_region"]!.AsArray(), r => Assert.Equal(0, r!["secondary_slots"]!.GetValue<int>()));
    }

    // Hermitage's only tech works Thursday, so Tuesday is an empty cell: a day alone and a range both lend to it.
    [DbFact]
    public async Task A_day_reads_the_same_alone_as_inside_a_longer_range()
    {
        var thursday = Day.AddDays(2);
        var hermitage = B("shift", "08:00", "17:00", "h", "Hermitage", "INS") with
        {
            WorkDate = thursday,
            StartsAt = thursday.ToDateTime(new TimeOnly(8, 0)),
            EndsAt = thursday.ToDateTime(new TimeOnly(17, 0)),
        };
        using var api = new Api([hermitage, B("shift", "08:00", "17:00", "e", "St Louis West", "INS") with { SecondaryRegions = "Hermitage" }]);
        var alone = await api.Get("/api/v1/calendar/2026-10-06");
        var range = (await api.Get("/api/v1/calendar?days=3"))["days"]![0]!;
        Assert.Equal(3, SecondarySlots(alone, "Hermitage"));
        Assert.Equal(3, SecondarySlots(range, "Hermitage"));
        Assert.Equal(0, alone["by_region"]!.AsArray().Single(r => r!["region"]!.GetValue<string>() == "Hermitage")!["techs_on"]!.GetValue<int>());
    }

    // The calendar's borrowed windows are the VP sheet's for the same date and area.
    [DbFact]
    public async Task Calendar_borrowed_windows_match_the_install_sheet()
    {
        using var api = new Api(Lending);
        var calendar = await api.Get("/api/v1/calendar/2026-10-06?regions=grouped");
        var days = Availability.TechDays(Lending, new DateTime(2026, 10, 6, 7, 0, 0), Day, Day);
        var grid = InstallAvailability.Build(days, CapacityRollup.UnassignedWork(Lending, Day, Day), [Day], Day);
        Assert.All(grid.Rows, row => Assert.Equal(row.Days[0].Borrowed, SecondarySlots(calendar, row.Area)));
        Assert.Equal(3, grid.Rows.Single(r => r.Area == "Central MO").Days[0].Borrowed);
    }

    [DbFact]
    public async Task Calendar_day_drill_down()
    {
        using var api = new Api(Blocks);
        var body = await api.Get("/api/v1/calendar/2026-10-06?region=North");
        var tech = Assert.Single(body["techs"]!.AsArray())!;
        Assert.Equal("a", tech["tech_id"]!.GetValue<string>());
        Assert.Equal((3, 4), (tech["free_slots"]!.GetValue<int>(), tech["bookable_slots"]!.GetValue<int>()));
        Assert.Equal(["j1"], Strings(tech["work"], "ref_id"));
        // Now is 07:00, so the lead time doesn't clip the 10:00 start.
        Assert.Equal("2026-10-06T10:00:00", tech["free"]![0]!["open_from"]!.GetValue<string>());
        Assert.Equal(["u1"], Strings(body["unassigned"], "ref_id"));
        Assert.Equal(1, body["totals"]!["techs_on"]!.GetValue<int>());
    }

    [DbFact]
    public async Task Skill_filter_keeps_only_unassigned_work_needing_that_skill()
    {
        using var api = new Api(
            [
                B("shift", "08:00", "17:00", "a", "North", "VIP, GP"),
                B("job_unassigned", "09:00", "11:00", "", "North", "VIP", "u1"),
                B("job_unassigned", "09:00", "11:00", "", "North", "MDU, VIP", "u2"),
                B("job_unassigned", "09:00", "11:00", "", "North", "MDU", "u3"),
                B("job_unassigned", "09:00", "11:00", "", "North", reference: "u4"),
            ]
        );
        var vip = await api.Get("/api/v1/calendar/2026-10-06?skill=vip");
        Assert.Equal(["u1", "u2"], Strings(vip["unassigned"], "ref_id"));
        Assert.Equal(["VIP", "MDU, VIP", "MDU", ""], Strings((await api.Get("/api/v1/calendar/2026-10-06"))["unassigned"], "skills"));
        var days = await api.Get("/api/v1/calendar?days=1&skill=MDU");
        Assert.Equal(2, days["days"]![0]!["totals"]!["unassigned_jobs"]!.GetValue<int>());
        Assert.Equal(4, (await api.Get("/api/v1/calendar?days=1"))["days"]![0]!["totals"]!["unassigned_jobs"]!.GetValue<int>());
    }

    [DbFact]
    public async Task Capacity_kpis()
    {
        using var api = new Api(Blocks);
        var body = await api.Get("/api/v1/kpis/capacity?days=2");
        Assert.Equal(2, body["series"]!.AsArray().Count);
        // a's job takes one of the eight windows.
        Assert.Equal(0.125, body["series"]![0]!["utilization"]!.GetValue<double>());
        Assert.Equal((8, 1, 7), (body["series"]![0]!["bookable_slots"]!.GetValue<int>(), body["series"]![0]!["booked_slots"]!.GetValue<int>(), body["series"]![0]!["free_slots"]!.GetValue<int>()));
        Assert.Equal(["North", "South"], Strings(body["by_region"], "region"));
    }

    [DbFact]
    public async Task Trend_series_leave_out_sundays()
    {
        using var api = new Api(Blocks);
        // 2026-10-10 is a Saturday.
        var capacity = await api.Get("/api/v1/kpis/capacity?start=2026-10-10&days=3");
        Assert.Equal(["2026-10-10", "2026-10-12"], Strings(capacity["series"], "date"));
    }

    [DbFact]
    public async Task A_sunday_without_a_morning_plan_stays_in_the_outcome_series()
    {
        using var api = new Api(Blocks);
        // The only snapshot is 10/06, so Sunday 10/11 has no morning plan: unknown, not empty.
        var outcomes = await api.Get("/api/v1/kpis/outcomes?start=2026-10-10&end=2026-10-12");
        Assert.Equal(["2026-10-10", "2026-10-11", "2026-10-12"], Strings(outcomes["days"], "date"));
        Assert.Equal("no_morning", outcomes["days"]![1]!["status"]!.GetValue<string>());
    }

    [DbFact]
    public async Task A_sunday_with_work_stays_in_the_trend_series()
    {
        var sunday = new DateOnly(2026, 10, 11);
        var shift = B("shift_tc", "08:00", "17:00", "t", "North", "TC");
        using var api = new Api(
            [
                .. Blocks,
                shift with
                {
                    WorkDate = sunday,
                    StartsAt = sunday.ToDateTime(TimeOnly.Parse("08:00")),
                    EndsAt = sunday.ToDateTime(TimeOnly.Parse("17:00")),
                },
            ]
        );
        var tc = await api.Get("/api/v1/kpis/capacity?start=2026-10-10&days=3&calendar=tc");
        Assert.Equal(["2026-10-10", "2026-10-11", "2026-10-12"], Strings(tc["series"], "date"));
    }

    [DbFact]
    public async Task A_worked_sunday_with_no_bookable_slots_stays_in_the_trend_series()
    {
        // Sunday 10/04 is before today, so its windows are all past the lead time; 10/11 has a shift too short for a window.
        var (past, short_) = (new DateOnly(2026, 10, 4), new DateOnly(2026, 10, 11));
        static Block OnDay(Block b, DateOnly day) =>
            b with { WorkDate = day, StartsAt = day.ToDateTime(TimeOnly.FromDateTime(b.StartsAt)), EndsAt = day.ToDateTime(TimeOnly.FromDateTime(b.EndsAt)) };
        using var api = new Api(
            [
                .. Blocks,
                OnDay(B("shift_tc", "08:00", "17:00", "t", "North", "TC"), past),
                OnDay(B("shift_tc", "08:00", "09:00", "t", "North", "TC"), short_),
            ]
        );
        var pastDay = await api.Get("/api/v1/kpis/capacity?start=2026-10-04&days=1&calendar=tc");
        Assert.Equal(["2026-10-04"], Strings(pastDay["series"], "date"));
        Assert.Equal(0, pastDay["series"]![0]!["bookable_slots"]!.GetValue<int>());
        var shortDay = await api.Get("/api/v1/kpis/capacity?start=2026-10-11&days=1&calendar=tc");
        Assert.Equal(["2026-10-11"], Strings(shortDay["series"], "date"));
        Assert.Equal(0, shortDay["series"]![0]!["bookable_slots"]!.GetValue<int>());
    }

    [DbFact]
    public async Task Outcome_kpis()
    {
        using var api = new Api(Blocks);
        var body = await api.Get("/api/v1/kpis/outcomes?start=2026-10-06&end=2026-10-06");
        var day = Assert.Single(body["days"]!.AsArray())!;
        Assert.True(day["provisional"]!.GetValue<bool>());
        Assert.Equal(1, day["job"]!["planned"]!.GetValue<int>());
        Assert.Equal("North", body["by_region"]![0]!["region"]!.GetValue<string>());
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/kpis/outcomes?start=2026-10-06&end=2026-10-01"));
    }

    static Block Located(Block b, double? lat, double? lon, string issue = "") => b with { Latitude = lat, Longitude = lon, AddressIssue = issue };

    static readonly Block[] Mapped =
    [
        B("shift", "08:00", "17:00", "a", "North", "INS"),
        Located(B("job", "08:00", "10:00", "a", reference: "j1"), 40.123456, -100.654321),
        Located(B("job", "08:00", "10:00", "b", reference: "j1"), 40.123456, -100.654321),
        Located(B("job_unassigned", "09:00", "11:00", "", "South", reference: "u1"), null, null, "no_gps"),
        Located(B("job", "12:00", "13:00", "a", reference: "j2", status: "X"), 38.9, -92.3),
    ];

    [DbFact]
    public async Task Map_rounds_coordinates_and_merges_two_tech_jobs()
    {
        using var api = new Api(Mapped);
        var body = await api.Get("/api/v1/map");
        var point = Assert.Single(body["points"]!.AsArray())!;
        Assert.Equal(("j1", 40.123, -100.654), (point["ref_id"]!.GetValue<string>(), point["lat"]!.GetValue<double>(), point["lon"]!.GetValue<double>()));
        Assert.Equal("North", point["region"]!.GetValue<string>());
        Assert.Equal(["a", "b"], Strings(point["techs"], "tech_id"));
        Assert.False(body["exact"]!.GetValue<bool>());
        var unmapped = Assert.Single(body["unmapped"]!.AsArray())!;
        Assert.Equal(("u1", "no_gps"), (unmapped["ref_id"]!.GetValue<string>(), unmapped["address_issue"]!.GetValue<string>()));
        Assert.False(unmapped.AsObject().ContainsKey("lat"));
    }

    static readonly Block[] WithBusiness =
    [
        B("shift", "08:00", "17:00", "a", "North", "INS"),
        Located(B("job_business", "08:00", "10:00", "a", "Elsewhere", reference: "b1"), 40.123456, -100.654321),
        Located(B("ticket_business", "13:00", "14:00", "a", "Elsewhere", reference: "b2"), 40.2, -100.6),
    ];

    [DbFact]
    public async Task Business_work_blocks_a_techs_time_and_shows_on_no_other_view()
    {
        using var api = new Api(WithBusiness);
        var tech = Assert.Single((await api.Get("/api/v1/calendar/2026-10-06"))["techs"]!.AsArray())!;
        Assert.Equal(["job_business", "ticket_business"], Strings(tech["work"], "kind"));
        Assert.Equal((0, 0, 3.0), (tech["jobs"]!.GetValue<int>(), tech["tickets"]!.GetValue<int>(), tech["booked_h"]!.GetValue<double>()));
        Assert.Empty((await api.Get("/api/v1/map"))["points"]!.AsArray());
        Assert.Empty((await api.Get("/api/v1/map"))["unmapped"]!.AsArray());
        Assert.Equal(["North"], (await api.Get("/api/v1/filters"))["regions"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [DbFact]
    public async Task Map_lists_a_point_with_half_its_coordinates_as_unmapped()
    {
        using var api = new Api([Located(B("job", "08:00", "10:00", reference: "j1"), 40.1, null)]);
        var body = await api.Get("/api/v1/map");
        Assert.Empty(body["points"]!.AsArray());
        Assert.Equal(["j1"], Strings(body["unmapped"], "ref_id"));
    }

    [DbFact]
    public async Task No_region_filter_selects_the_blank_region()
    {
        using var api = new Api([.. Blocks, B("time_off", "00:00", "23:59", "c")]);
        var body = await api.Get("/api/v1/calendar/2026-10-06?region=(none)");
        Assert.Equal(["c"], Strings(body["techs"], "tech_id"));
        Assert.Equal(3, (await api.Get("/api/v1/calendar/2026-10-06"))["techs"]!.AsArray().Count);
    }

    [DbFact]
    public async Task A_shift_with_no_region_is_not_capacity()
    {
        using var api = new Api([.. Blocks, B("shift", "08:00", "17:00", "c", "", "INS")]);
        var body = await api.Get("/api/v1/calendar/2026-10-06");
        Assert.DoesNotContain("c", Strings(body["techs"], "tech_id"));
    }

    [DbFact]
    public async Task Map_serves_exact_coordinates_only_when_configured()
    {
        using var api = new Api(Mapped, exact: true);
        Assert.Equal(40.123456, (await api.Get("/api/v1/map"))["points"]![0]!["lat"]!.GetValue<double>());
    }

    [DbFact]
    public async Task Map_filters()
    {
        using var api = new Api(Mapped);
        Assert.Empty((await api.Get("/api/v1/map?region=South"))["points"]!.AsArray());
        Assert.Empty((await api.Get("/api/v1/map?kind=ticket"))["unmapped"]!.AsArray());
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/map?kind=bogus"));
    }

    [DbFact]
    public async Task Map_shows_completed_work_unless_hidden()
    {
        using var api = new Api(
            [
                Located(B("job", "08:00", "09:00", reference: "j1", status: "C"), 40, -100),
                Located(B("ticket", "09:00", "10:00", reference: "t1", status: "C"), 40, -100),
                Located(B("ticket", "10:00", "11:00", reference: "t2", status: "R"), 40, -100),
                Located(B("ticket", "11:00", "12:00", reference: "t3", status: "O"), 40, -100),
                Located(B("ticket", "12:00", "13:00", reference: "t4", status: "D"), 40, -100),
                Located(B("job", "13:00", "14:00", reference: "j2", status: "X"), 40, -100),
            ]
        );
        Assert.Equal(["j1", "t1", "t2", "t3"], Strings((await api.Get("/api/v1/map"))["points"], "ref_id"));
        var open = await api.Get("/api/v1/map?completed=false");
        Assert.Equal(["t3"], Strings(open["points"], "ref_id"));
        Assert.False(open["filters"]!["completed"]!.GetValue<bool>());
    }

    [DbFact]
    public async Task Diagnostics()
    {
        using var api = new Api(Blocks);
        var body = await api.Get("/api/v1/diagnostics");
        var summary = body["summary"]!.AsArray().ToDictionary(c => c!["id"]!.GetValue<string>());
        Assert.Equal(0, summary["work_without_shift"]!["count"]!.GetValue<int>());
        Assert.False(summary["work_address_issue"]!["available"]!.GetValue<bool>());
        Assert.Equal(body["summary"]!.AsArray().Count, body["checks"]!.AsArray().Count);
        var tech = await api.Get("/api/v1/diagnostics?group=tech_setup");
        Assert.Equal(["tech_setup"], Strings(tech["checks"], "group").Distinct());
        Assert.Equal(["double_booked"], Strings((await api.Get("/api/v1/diagnostics?check=double_booked"))["checks"], "id"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/diagnostics?group=nope"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/diagnostics?check=nope"));
    }

    [DbFact]
    public async Task A_sunday_has_slots_on_the_tc_calendar_only()
    {
        var sunday = new DateOnly(2026, 10, 11);
        static Block OnSunday(Block b, DateOnly day) =>
            b with { WorkDate = day, StartsAt = day.ToDateTime(TimeOnly.FromDateTime(b.StartsAt)), EndsAt = day.ToDateTime(TimeOnly.FromDateTime(b.EndsAt)) };
        using var api = new Api([OnSunday(B("shift_tc", "08:00", "19:00", "t", "North", "TC"), sunday), OnSunday(B("shift", "08:00", "19:00", "a", "North", "INS"), sunday)]);
        var tc = (await api.Get("/api/v1/calendar/2026-10-11?calendar=tc"))["totals"]!;
        Assert.Equal((5, 5, 0, 1), (tc["bookable_slots"]!.GetValue<int>(), tc["free_slots"]!.GetValue<int>(), tc["booked_slots"]!.GetValue<int>(), tc["techs_on"]!.GetValue<int>()));
        var install = (await api.Get("/api/v1/calendar/2026-10-11"))["totals"]!;
        Assert.Equal((0, 0, 0), (install["bookable_slots"]!.GetValue<int>(), install["free_slots"]!.GetValue<int>(), install["techs_on"]!.GetValue<int>()));
    }

    [DbFact]
    public async Task Tc_calendar_is_separate_from_install()
    {
        Block[] blocks =
        [
            .. Blocks,
            B("shift_tc", "08:00", "17:00", "t", "North", "TC"),
            B("shift_tc", "08:00", "17:00", "b", "South", "INS"), // b is a dual tech
            B("ticket", "09:00", "10:00", "t", reference: "tk1"),
        ];
        using var api = new Api(blocks);
        var install = (await api.Get("/api/v1/calendar?days=1"))["days"]![0]!["totals"]!;
        var tc = (await api.Get("/api/v1/calendar?days=1&calendar=tc"))["days"]![0]!["totals"]!;
        Assert.Equal(2, install["techs_on"]!.GetValue<int>());
        Assert.Equal((2, 1), (tc["techs_on"]!.GetValue<int>(), tc["tickets"]!.GetValue<int>()));
        Assert.Equal(["b", "t"], Strings((await api.Get("/api/v1/calendar/2026-10-06?calendar=tc"))["techs"], "tech_id"));
        Assert.Equal((HttpStatusCode)422, await api.Status("/api/v1/calendar?calendar=bogus"));
        var techs = (await api.Get("/api/v1/filters"))["techs"]!.AsArray()
            .ToDictionary(t => t!["tech_id"]!.GetValue<string>(), t => t!["calendar"]!.GetValue<string>());
        Assert.Equal(new Dictionary<string, string> { ["a"] = "install", ["b"] = "both", ["t"] = "tc" }, techs);
    }
}
