using Dapper;

namespace TechAvail.Data.Tests;

public class SchemaTests
{
    [DbFact]
    public void Baseline_creates_the_schema()
    {
        using var db = new TestDatabase();
        using var connection = db.Open();
        var tables = connection.Query<string>(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY 1"
        );
        Assert.Equal(
            ["blocks", "current_blocks", "job_outcomes", "outcome_days", "schemaversions", "slots", "snapshots"],
            tables
        );
    }

    [DbFact]
    public void Migrating_twice_is_a_no_op()
    {
        using var db = new TestDatabase();
        Schema.Migrate(db.ConnectionString);
        using var connection = db.Open();
        var scripts = typeof(Schema).Assembly.GetManifestResourceNames().Count(n => n.EndsWith(".sql", StringComparison.Ordinal));
        Assert.Equal(scripts, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM schemaversions"));
    }

    [DbFact]
    public void The_kind_check_takes_business_kinds_after_the_legacy_blocks_rename()
    {
        // A database from the per-snapshot layout: its blocks table, with its own kind check, becomes blocks_legacy.
        using var db = new TestDatabase(migrate: false);
        using (var connection = db.Open())
            connection.Execute(
                """
                CREATE TABLE blocks (
                    id BIGSERIAL PRIMARY KEY, snapshot_id BIGINT, kind TEXT NOT NULL CHECK (kind IN ('shift', 'job')),
                    work_date DATE, tech_id TEXT, tech_name TEXT, starts_at TIMESTAMP, ends_at TIMESTAMP, ref_id TEXT,
                    status TEXT, department TEXT, region TEXT, skills TEXT, task_type TEXT, modified_at TIMESTAMP,
                    modified_by TEXT, enroute_at TIMESTAMP, inprogress_at TIMESTAMP, prereqs_status TEXT,
                    address_issue TEXT, latitude DOUBLE PRECISION, longitude DOUBLE PRECISION, gps_precision TEXT
                );
                CREATE INDEX blocks_snapshot_idx ON blocks (snapshot_id);
                """
            );
        Schema.Migrate(db.ConnectionString);
        using var migrated = db.Open();
        Assert.Equal(1, migrated.ExecuteScalar<int>("SELECT COUNT(*) FROM pg_constraint WHERE conrelid = 'blocks'::regclass AND contype = 'c'"));
        migrated.Execute("INSERT INTO snapshots (message_id, channel, status) VALUES ('<1>', 'email', 'ok')");
        const string insert =
            "INSERT INTO blocks (first_snapshot_id, kind, work_date, tech_id, tech_name, starts_at, ends_at) "
            + "SELECT 1, @kind, '2026-10-06', 't', 'T', '2026-10-06 09:00', '2026-10-06 10:00'";
        migrated.Execute(insert, new { kind = "job_business" });
        migrated.Execute(insert, new { kind = "ticket_business" });
        migrated.Execute(insert, new { kind = "closed" });
        Assert.ThrowsAny<Exception>(() => migrated.Execute(insert, new { kind = "meeting" }));
    }

    [DbFact]
    public void Baseline_runs_on_a_database_that_predates_the_journal()
    {
        // The live database was created before the migrations journal: the baseline must apply
        // cleanly on top of it.
        using var db = new TestDatabase(migrate: false);
        var baseline = new StreamReader(
            typeof(Schema).Assembly.GetManifestResourceStream("TechAvail.Data.Migrations.0001_baseline.sql")!
        ).ReadToEnd();
        using (var connection = db.Open())
            connection.Execute(baseline);
        Schema.Migrate(db.ConnectionString);
    }
}
