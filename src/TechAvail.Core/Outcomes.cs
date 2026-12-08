using TechAvail.Core.Parsing;

namespace TechAvail.Core;

public sealed record Snapshot(long Id, DateTime At);

public sealed class Planned(string kind, string refId, string techId, string techName, DateTime plannedStart)
{
    public string Kind { get; } = kind;
    public string RefId { get; } = refId;
    public string TechId { get; } = techId;
    public string TechName { get; } = techName;
    public DateTime PlannedStart { get; } = plannedStart;

    public OrderedDictionary<string, string> Outcomes { get; init; } = [];
    public string Reached { get; set; } = "unknown";
    public string? IncompleteReason { get; set; }
    public bool? PrereqsOpen { get; set; }
    public string Region { get; init; } = "";
    public string TaskType { get; init; } = "";
}

public sealed record DayOutcome(
    DateOnly Day,
    string Status, // "ok" or "no_morning"
    Snapshot? Morning = null,
    List<Planned>? Items = null,
    OrderedDictionary<string, int>? AddedAfterMorning = null
)
{
    public List<Planned> Items { get; init; } = Items ?? [];
    public OrderedDictionary<string, int> AddedAfterMorning { get; init; } = AddedAfterMorning ?? [];
}

// Customer + Socket + NoReason = Total; ByReason counts the codes behind Customer and Socket.
public sealed record PulledCounts(
    int Total,
    int InProgress,
    int EnRoute,
    int NotStarted,
    int Unknown,
    int PrereqsOpen,
    int Customer,
    int Socket,
    int NoReason,
    Dictionary<string, int> ByReason
)
{
    public int Reached(string name) =>
        name switch
        {
            "in_progress" => InProgress,
            "en_route" => EnRoute,
            "not_started" => NotStarted,
            "unknown" => Unknown,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
}

public record KindSummary(int Planned, int CompletedD0, int CompletedD1, int CompletedD2, Dictionary<string, int> AsOfD2, int AddedAfterMorning);

public sealed record JobSummary(
    int Planned,
    int CompletedD0,
    int CompletedD1,
    int CompletedD2,
    Dictionary<string, int> AsOfD2,
    int AddedAfterMorning,
    PulledCounts PulledD0
) : KindSummary(Planned, CompletedD0, CompletedD1, CompletedD2, AsOfD2, AddedAfterMorning);

public sealed record DaySummary(JobSummary Job, KindSummary Ticket);

// Rules: docs/business-rules.md#outcomes
public static class Outcomes
{
    static readonly TimeOnly Morning = new(6, 0);
    static readonly TimeSpan MorningWindow = TimeSpan.FromHours(1);

    public static readonly string[] Checkpoints = ["d0", "d1", "d2"];

    const int SentinelYear = 9999;
    static readonly string[] InHouse = ["FIELD", "TC"];
    public static readonly Dictionary<string, string[]> CompletedStatuses = new() { ["job"] = ["C"], ["ticket"] = ["C", "R"] };
    public static readonly Dictionary<string, string[]> CanceledStatuses = new() { ["job"] = ["U", "X"], ["ticket"] = ["D"] };

    // The history covers installs only; rows from before the feed carried a task_type have "".
    static readonly string[] InstallTypes = ["3", "23", "36", "120"];

    // Dead before the day started, so never part of the morning plan.
    static readonly Dictionary<string, string[]> NotPlanned = new() { ["job"] = ["U", "X"], ["ticket"] = ["D"] };

    public static readonly string[] OutcomeNames =
    [
        "completed",
        "canceled",
        "handed_off",
        "unscheduled",
        "rescheduled",
        "unassigned",
        "open",
        "missing",
    ];
    public static readonly string[] Kinds = ["job", "ticket"];

    static readonly string[] Pulled = ["canceled", "unscheduled", "rescheduled"];

    public static readonly string[] ReachedNames = ["in_progress", "en_route", "not_started", "unknown"];

    // A pre-drop/pre-bury that isn't Completed or dropped can keep the install from going in.
    static readonly string[] PrereqsDone = ["C", "U", "X"];

    // job_moved / job_unassigned are the same job off the calendar or without a tech.
    public static string BaseKind(string kind) => kind.Split('_', 2)[0];

    public static Snapshot? FindMorning(IEnumerable<Snapshot> snapshots, DateOnly day)
    {
        var start = day.ToDateTime(Morning);
        return snapshots.Where(s => start <= s.At && s.At < start + MorningWindow).MinBy(s => s.At);
    }

    public static Snapshot? FindCheckpoint(IEnumerable<Snapshot> snapshots, Snapshot morning, DateOnly day, int offset)
    {
        var boundary = day.AddDays(offset + 1).ToDateTime(TimeOnly.MinValue);
        return snapshots.Where(s => morning.At <= s.At && s.At < boundary).MaxBy(s => s.At);
    }

    static Dictionary<(string, string), Block> Index(IEnumerable<Block> blocks)
    {
        var found = new Dictionary<(string, string), Block>();
        foreach (var block in blocks)
        {
            var kind = BaseKind(block.Kind);
            if (Kinds.Contains(kind) && !Availability.BusinessKinds.Contains(block.Kind) && block.RefId.Length > 0)
                found.TryAdd((kind, block.RefId), block);
        }
        return found;
    }

    // The work's region (the address geocode); otherwise the tech's shift region.
    public static OrderedDictionary<(string Kind, string RefId), Planned> PlannedItems(
        IEnumerable<Block> blocks,
        DateOnly day,
        IReadOnlyDictionary<string, string>? regions = null
    )
    {
        var planned = new OrderedDictionary<(string, string), Planned>();
        foreach (var block in blocks)
        {
            if (!Kinds.Contains(block.Kind) || block.WorkDate != day || block.RefId.Length == 0)
                continue;
            if (NotPlanned[block.Kind].Contains(block.Status))
                continue;
            if (block.Kind == "job" && block.TaskType.Length > 0 && !InstallTypes.Contains(block.TaskType))
                continue;
            planned.TryAdd(
                (block.Kind, block.RefId),
                new Planned(block.Kind, block.RefId, block.TechId, block.TechName, block.StartsAt)
                {
                    Region = block.Region.Length > 0 ? block.Region : regions?.GetValueOrDefault(block.TechId) ?? "",
                    TaskType = block.TaskType,
                }
            );
        }
        return planned;
    }

    public static string Classify(string kind, DateOnly day, Block? block)
    {
        if (block is null)
            return "missing";
        if (CompletedStatuses[kind].Contains(block.Status))
            return "completed";
        if (CanceledStatuses[kind].Contains(block.Status))
            return "canceled";
        var position = Position(day, block);
        // A reason can outlive a rebooking, so it only speaks for a job MBS still lists as new or one with no start that is not handed off.
        if (kind == "job" && (block.Status == "N" || position == "unscheduled") && IncompleteReasons.Parse(block.IncompleteReason) is { } reason)
            return reason.Bucket;
        return position;
    }

    static string Position(DateOnly day, Block block)
    {
        // Rows from before the feed carried a department have "", which says nothing.
        if (block.Department.Length > 0 && !InHouse.Contains(block.Department))
            return "handed_off";
        if (block.StartsAt.Year == SentinelYear)
            return "unscheduled";
        if (DateOnly.FromDateTime(block.StartsAt) != day)
            return "rescheduled";
        if (block.TechId.Length == 0)
            return "unassigned";
        return "open";
    }

    // Every task row carries modified_at once the feed query has the trace columns.
    public static string Reached(DateOnly day, Block? block)
    {
        if (block?.ModifiedAt is null)
            return "unknown";
        if (block.InprogressAt is { } inProgress && DateOnly.FromDateTime(inProgress) == day)
            return "in_progress";
        if (block.EnrouteAt is { } enRoute && DateOnly.FromDateTime(enRoute) == day)
            return "en_route";
        return "not_started";
    }

    public static bool? PrereqsOpen(Block? block)
    {
        if (block?.ModifiedAt is null)
            return null;
        var statuses = block
            .PrereqsStatus.Split(", ")
            .Where(item => item.Length > 0)
            .Select(item => item.Split(": ")[^1]);
        return statuses.Any(status => !PrereqsDone.Contains(status));
    }

    public static DayOutcome DayOutcome(
        DateOnly day,
        Snapshot? morning,
        IReadOnlyList<Block> morningBlocks,
        IReadOnlyDictionary<string, IReadOnlyList<Block>?> checkpoints,
        IReadOnlyDictionary<string, string>? regions = null
    )
    {
        if (morning is null)
            return new DayOutcome(day, "no_morning");
        var planned = PlannedItems(morningBlocks, day, regions);
        foreach (var name in Checkpoints.Where(checkpoints.ContainsKey))
        {
            if (checkpoints[name] is not { } blocks)
                continue;
            var found = Index(blocks);
            foreach (var (key, item) in planned)
                item.Outcomes[name] = Classify(item.Kind, day, found.GetValueOrDefault(key));
        }
        var added = Kinds.ToDictionary(k => k, _ => 0);
        if (checkpoints.GetValueOrDefault("d0") is { } d0)
        {
            var found = Index(d0);
            foreach (var (key, item) in planned)
            {
                item.Reached = Reached(day, found.GetValueOrDefault(key));
                item.IncompleteReason = found.GetValueOrDefault(key)?.IncompleteReason;
                item.PrereqsOpen = PrereqsOpen(found.GetValueOrDefault(key));
            }
            foreach (var key in PlannedItems(d0, day).Keys)
                if (!planned.ContainsKey(key))
                    added[key.Kind]++;
        }
        return new DayOutcome(
            day,
            "ok",
            morning,
            [
                .. planned
                    .Values.OrderBy(p => p.Kind, StringComparer.Ordinal)
                    .ThenBy(p => p.PlannedStart)
                    .ThenBy(p => p.RefId, StringComparer.Ordinal),
            ],
            new OrderedDictionary<string, int>(Kinds.Select(k => KeyValuePair.Create(k, added[k])))
        );
    }

    public static PulledCounts PulledCounts(IEnumerable<Planned> jobs)
    {
        var pulled = jobs.Where(i => Pulled.Contains(i.Outcomes.GetValueOrDefault("d0"))).ToList();
        int Reached(string name) => pulled.Count(i => i.Reached == name);
        // A code only explains the job if it names the bucket the job ended up in.
        var reasons = pulled
            .Select(i => IncompleteReasons.Parse(i.IncompleteReason) is { } r && r.Bucket == i.Outcomes["d0"] ? r : null)
            .ToList();
        int Owned(string owner) => reasons.Count(r => r?.Owner == owner);
        return new PulledCounts(
            pulled.Count,
            Reached("in_progress"),
            Reached("en_route"),
            Reached("not_started"),
            Reached("unknown"),
            pulled.Count(i => i.PrereqsOpen == true),
            Owned(IncompleteReasons.Customer),
            Owned(IncompleteReasons.Socket),
            reasons.Count(r => r is null),
            reasons.OfType<IncompleteReason>().GroupBy(r => r.Code).ToDictionary(g => g.Key, g => g.Count())
        );
    }

    public static DaySummary Summarise(DayOutcome outcome)
    {
        KindSummary Kind(string kind)
        {
            var items = outcome.Items.Where(i => i.Kind == kind).ToList();
            int Completed(string checkpoint) => items.Count(i => i.Outcomes.GetValueOrDefault(checkpoint) == "completed");
            var latest = items.Select(i => i.Outcomes.GetValueOrDefault("d2")).ToList();
            return new KindSummary(
                items.Count,
                Completed("d0"),
                Completed("d1"),
                Completed("d2"),
                OutcomeNames.ToDictionary(name => name, name => latest.Count(l => l == name)),
                outcome.AddedAfterMorning.GetValueOrDefault(kind)
            );
        }
        var job = Kind("job");
        return new DaySummary(
            new JobSummary(
                job.Planned,
                job.CompletedD0,
                job.CompletedD1,
                job.CompletedD2,
                job.AsOfD2,
                job.AddedAfterMorning,
                PulledCounts(outcome.Items.Where(i => i.Kind == "job"))
            ),
            Kind("ticket")
        );
    }
}
