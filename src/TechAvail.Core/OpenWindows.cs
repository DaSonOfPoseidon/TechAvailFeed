namespace TechAvail.Core;

// A tech-day's booking windows that no work has taken yet. Placing work and lending windows remove from Open.
public sealed class OpenWindows(TechDay tech, IEnumerable<DateTime> open)
{
    public TechDay Tech { get; } = tech;

    public HashSet<DateTime> Open { get; } = [.. open];
}
