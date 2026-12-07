using TechAvail.Core;
using Dapper;
using Npgsql;
using TechAvail.Core.Parsing;

namespace TechAvail.Data.Tests;

public class FeedStoreTests
{
    static Block Job(string reference, string status = "A") =>
        new()
        {
            Kind = "job",
            WorkDate = new DateOnly(2026, 10, 6),
            TechId = "t1",
            TechName = "T1",
            StartsAt = new DateTime(2026, 10, 6, 9, 0, 0),
            EndsAt = new DateTime(2026, 10, 6, 11, 0, 0),
            RefId = reference,
            Status = status,
            Region = "North",
            Skills = "",
            Latitude = 40.5,
        };

    static ParsedFeed Blocks(params Block[] blocks)
    {
        var feed = new ParsedFeed
        {
            Sha256 = Guid.NewGuid().ToString("N"),
            Format = "blocks",
            GeneratedAt = new DateTimeOffset(2026, 10, 6, 6, 15, 0, TimeSpan.FromHours(-5)),
        };
        feed.Blocks.AddRange(blocks);
        return feed;
    }

    static long Save(FeedStore store, string id, ParsedFeed? feed, string? error = null) =>
        store.Save(id, "email", "TechAvailFeed", "f.csv", null, DateTimeOffset.UtcNow, feed, error: error);

    static List<BlockKey> At(NpgsqlConnection connection, long snapshot)
    {
        using var command = new NpgsqlCommand(
            $"SELECT {FeedStore.BlockColumns} FROM blocks WHERE {FeedStore.AtSnapshot} ORDER BY id",
            connection
        );
        command.Parameters.AddWithValue("snapshot", snapshot);
        using var reader = command.ExecuteReader();
        var rows = new List<BlockKey>();
        while (reader.Read())
            rows.Add(FeedStore.ReadKey(reader, 0));
        return rows;
    }

    // Every notification on FeedStore.ChangedChannel while act runs, once its transactions commit.
    static List<string> Notified(TestDatabase db, Action act)
    {
        using var listener = db.Open();
        var channels = new List<string>();
        listener.Notification += (_, e) => channels.Add(e.Channel);
        using (var listen = new NpgsqlCommand($"LISTEN {FeedStore.ChangedChannel}", listener))
            listen.ExecuteNonQuery();
        act();
        while (listener.Wait(TimeSpan.FromMilliseconds(500))) { }
        return channels;
    }

    [DbFact]
    public void Every_saved_snapshot_and_finalized_day_is_announced()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        Assert.Equal(
            [FeedStore.ChangedChannel, FeedStore.ChangedChannel, FeedStore.ChangedChannel],
            Notified(
                db,
                () =>
                {
                    Save(store, "<1>", Blocks(Job("a")));
                    Save(store, "<2>", null, error: "bad");
                    store.SaveDay(new DayOutcome(new DateOnly(2026, 10, 6), "no_morning"));
                }
            )
        );
    }

    [DbFact]
    public void Each_snapshot_is_reconstructable_from_the_diff()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var first = Save(store, "<1>", Blocks(Job("a"), Job("b"), Job("b")));
        var second = Save(store, "<2>", Blocks(Job("b"), Job("a", status: "C"), Job("c")));
        var third = Save(store, "<3>", Blocks(Job("b"), Job("a", status: "C"), Job("c")));
        using var connection = db.Open();
        Assert.Equal(Sorted(Job("a"), Job("b"), Job("b")), Sorted(At(connection, first)));
        Assert.Equal(Sorted(Job("b"), Job("a", status: "C"), Job("c")), Sorted(At(connection, second)));
        Assert.Equal(Sorted(At(connection, second)), Sorted(At(connection, third)));
        // The unchanged third run wrote nothing; the second closed a and one b, and added two rows.
        Assert.Equal(5, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM blocks"));
        Assert.Equal(
            2,
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM blocks WHERE closed_snapshot_id = @second", new { second })
        );
    }

    static List<BlockKey> Sorted(params Block[] blocks) => Sorted(blocks.Select(BlockKey.From));

    static List<BlockKey> Sorted(IEnumerable<BlockKey> keys) => [.. keys.OrderBy(k => k.ToString(), StringComparer.Ordinal)];

    [DbFact]
    public void The_moved_sentinel_date_is_stored_as_a_date_not_infinity()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var moved = Job("a") with
        {
            Kind = "job_moved",
            WorkDate = new DateOnly(9999, 12, 31),
            StartsAt = new DateTime(9999, 12, 31),
            EndsAt = new DateTime(9999, 12, 31),
        };
        Save(store, "<1>", Blocks(moved));
        using var connection = db.Open();
        Assert.Equal(
            ("9999-12-31", "9999-12-31 00:00:00"),
            connection.QuerySingle<(string, string)>("SELECT work_date::text, starts_at::text FROM blocks")
        );
    }

    [DbFact]
    public void Statuses_follow_the_feed()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        Save(store, "<ok>", Blocks(Job("a")));
        Save(store, "<empty>", Blocks());
        Save(store, "<error>", null, error: "missing columns: kind");
        using var connection = db.Open();
        var rows = connection
            .Query<(string, string, int, string?)>("SELECT message_id, status, row_count, error FROM snapshots ORDER BY id")
            .ToList();
        Assert.Equal(
            [("<ok>", "ok", 1, null), ("<empty>", "empty", 0, null), ("<error>", "error", 0, "missing columns: kind")],
            rows
        );
        // An empty run leaves the blocks of the last good one open.
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM current_blocks"));
        Assert.True(store.Seen("<empty>"));
        Assert.False(store.Seen("<other>"));
    }

    [DbFact]
    public void Slots_are_copied_per_snapshot()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var feed = new ParsedFeed { Sha256 = "x" };
        feed.Slots.Add(
            new Slot(new DateOnly(2026, 9, 28), "t1", "T1", new DateTime(2026, 9, 28, 8, 0, 0), new DateTime(2026, 9, 28, 10, 30, 0), 150, "North", "CONN")
        );
        var id = Save(store, "<s>", feed);
        using var connection = db.Open();
        Assert.Equal(
            (id, 150, "slots"),
            connection.QuerySingle<(long, int, string)>(
                "SELECT s.snapshot_id, s.open_minutes, n.format FROM slots s JOIN snapshots n ON n.id = s.snapshot_id"
            )
        );
    }

    [DbFact]
    public void A_null_column_from_an_older_export_is_replaced()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var first = Save(store, "<1>", Blocks(Job("a")));
        using var connection = db.Open();
        connection.Execute("UPDATE blocks SET department = NULL");
        var second = Save(store, "<2>", Blocks(Job("a")));
        Assert.Equal([second], connection.Query<long>("SELECT first_snapshot_id FROM current_blocks"));
        Assert.Equal([second], connection.Query<long>("SELECT closed_snapshot_id FROM blocks WHERE first_snapshot_id = @first", new { first }));
    }

    [DbFact]
    public void Set_region_round_trips_and_an_export_without_it_keeps_rows_open()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var first = Save(store, "<1>", Blocks(Job("a")));
        Save(store, "<2>", Blocks(Job("a")));
        using var connection = db.Open();
        Assert.Equal([first], connection.Query<long>("SELECT first_snapshot_id FROM current_blocks"));
        Save(store, "<3>", Blocks(Job("a") with { SetRegion = "South" }));
        Assert.Equal("South", Assert.Single(store.Latest()!.Blocks!).SetRegion);
    }

    [DbFact]
    public void Secondary_regions_round_trip_and_a_changed_value_closes_the_row()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var first = Save(store, "<1>", Blocks(Job("a"), Job("b")));
        using var connection = db.Open();
        Save(store, "<2>", Blocks(Job("a"), Job("b")));
        Assert.Equal([first, first], connection.Query<long>("SELECT first_snapshot_id FROM current_blocks"));

        var third = Save(store, "<3>", Blocks(Job("a") with { SecondaryRegions = "North;South" }, Job("b")));
        Assert.Equal([third], connection.Query<long>("SELECT first_snapshot_id FROM blocks WHERE secondary_regions IS NOT NULL"));
        Assert.Equal(1, connection.QuerySingle<int>("SELECT count(*) FROM blocks WHERE closed_snapshot_id = @third", new { third }));
        Assert.Equal("North;South", store.Latest()!.Blocks!.Single(b => b.RefId == "a").SecondaryRegions);
        Assert.Null(store.Latest()!.Blocks!.Single(b => b.RefId == "b").SecondaryRegions);

        var fourth = Save(store, "<4>", Blocks(Job("a") with { SecondaryRegions = "North" }, Job("b")));
        Assert.Equal([fourth], connection.Query<long>("SELECT first_snapshot_id FROM blocks WHERE secondary_regions = 'North'"));
        Assert.Equal(1, connection.QuerySingle<int>("SELECT count(*) FROM blocks WHERE closed_snapshot_id = @fourth", new { fourth }));
    }

    [DbFact]
    public void Incomplete_reason_is_stored_once_and_a_blank_one_leaves_old_rows_open()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var first = Save(store, "<1>", Blocks(Job("a"), Job("b")));
        using var connection = db.Open();
        Save(store, "<2>", Blocks(Job("a") with { IncompleteReason = null }, Job("b")));
        Assert.Equal([first, first], connection.Query<long>("SELECT first_snapshot_id FROM current_blocks"));

        var third = Save(store, "<3>", Blocks(Job("a") with { IncompleteReason = "NOTHOME" }, Job("b")));
        Assert.Equal([third], connection.Query<long>("SELECT first_snapshot_id FROM blocks WHERE incomplete_reason = 'NOTHOME'"));
        Assert.Equal(2, connection.QuerySingle<int>("SELECT count(*) FROM current_blocks"));
        Assert.Equal(["NOTHOME"], connection.Query<string>("SELECT incomplete_reason FROM current_blocks WHERE incomplete_reason IS NOT NULL"));
        Assert.Equal(1, connection.QuerySingle<int>("SELECT count(*) FROM blocks WHERE closed_snapshot_id = @third", new { third }));
        Assert.Equal("NOTHOME", store.Latest()!.Blocks!.Single(b => b.RefId == "a").IncompleteReason);
    }

    [DbFact]
    public void Rewind_then_replay_with_a_missing_run_rebuilds_every_other_run_unchanged()
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var s1 = Save(store, "<1>", Blocks(Job("a")));
        var s2 = Save(store, "<2>", Blocks(Job("a"), Job("b")));
        var s3 = Save(store, "<3>", Blocks(Job("b", "E")));
        using var connection = db.Open();
        var before = new[] { s2, s3 }.Select(id => At(connection, id)).ToList();
        var ingested = connection.QuerySingle<DateTime>("SELECT ingested_at FROM snapshots WHERE id = @s3", new { s3 });

        var removed = store.Rewind(s2, new DateOnly(2026, 10, 6));
        Assert.Equal(["<2>", "<3>"], removed.Keys.Order());
        // The open rows are s1's again: what s2 and s3 closed is reopened.
        Assert.Equal(At(connection, s1), At(connection, long.MaxValue));

        var r2 = Save(store, "<2>", Blocks(Job("a"), Job("b")));
        var middle = Save(store, "<2b>", Blocks(Job("b"), Job("c")));
        var r3 = Save(store, "<3>", Blocks(Job("b", "E")));
        store.SetIngestedAt(removed);

        Assert.Equal(before, new[] { r2, r3 }.Select(id => At(connection, id)).ToList());
        Assert.Equal(["b", "c"], At(connection, middle).Select(k => k.RefId));
        Assert.Equal(ingested, connection.QuerySingle<DateTime>("SELECT ingested_at FROM snapshots WHERE id = @r3", new { r3 }));
    }

    [DbTheory]
    [InlineData("2026-10-04", true)]
    [InlineData("2026-10-03", false)]
    public void Rewind_refuses_to_undo_finalized_outcome_history_its_checkpoints_read(string finalized, bool refused)
    {
        using var db = new TestDatabase();
        var store = new FeedStore(db.ConnectionString);
        var s1 = Save(store, "<1>", Blocks(Job("a")));
        using var connection = db.Open();
        // A no_morning day has no snapshot id; its date alone decides.
        connection.Execute("INSERT INTO outcome_days (plan_date, status) VALUES (@day::date, 'no_morning')", new { day = finalized });
        // Replaying from 10-06 changes 10-04's d2 checkpoint, but nothing 10-03 reads.
        var rewind = () => store.Rewind(s1, new DateOnly(2026, 10, 6));
        if (refused)
            Assert.Throws<InvalidOperationException>(rewind);
        else
            Assert.Single(rewind());
    }
}
