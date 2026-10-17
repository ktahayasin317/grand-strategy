namespace GrandStrategy.Simulation;

/// <summary>One simulation subsystem, executed at a fixed point in the tick order.</summary>
public interface ITickStep
{
    /// <summary>Stable, unique name; used by tests and the debug overlay.</summary>
    string Name { get; }

    /// <summary>Execution order. Lower runs first. Must be unique.</summary>
    int Order { get; }

    void Execute(in TickContext context);
}

/// <summary>Everything a tick step is allowed to see and mutate.</summary>
public readonly struct TickContext
{
    public TickContext(SimulationState state, GameDate date, long tickIndex)
    {
        State = state;
        Date = date;
        TickIndex = tickIndex;
    }

    public SimulationState State { get; }
    public MapDefinition Map => State.Map;
    public GameDate Date { get; }
    public long TickIndex { get; }
}

/// <summary>
/// Fixed, documented tick order (spec §5). The pipeline sorts once by <see cref="ITickStep.Order"/>
/// and then always executes the same sequence, so identical inputs produce identical state.
/// </summary>
public sealed class TickPipeline
{
    private readonly List<ITickStep> _ordered;

    public TickPipeline(IEnumerable<ITickStep> steps)
    {
        var list = steps.ToList();
        var duplicateOrder = list.GroupBy(s => s.Order).FirstOrDefault(g => g.Count() > 1);
        if (duplicateOrder is not null)
            throw new InvalidOperationException($"tick step order {duplicateOrder.Key} is used by more than one step");
        var duplicateName = list.GroupBy(s => s.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicateName is not null)
            throw new InvalidOperationException($"tick step name '{duplicateName.Key}' is used more than once");
        _ordered = list.OrderBy(s => s.Order).ToList();
    }

    public IReadOnlyList<ITickStep> Steps => _ordered;

    /// <summary>Runs every step once, in fixed order. This is exactly one simulation tick.</summary>
    public void Run(in TickContext context)
    {
        foreach (var step in _ordered)
        {
            step.Execute(in context);
            context.State.RecordStepRun(step.Name);
        }
    }

    /// <summary>The canonical v1 tick order, with every subsystem present as an explicit step.</summary>
    public static TickPipeline CreateDefault() => new(new ITickStep[]
    {
        new EconomyStep(),
        new ProductionStep(),
        new ConstructionStep(),
        new ResearchStep(),
        new DiplomacyStep(),
        new AiDecisionStep(),
        new ArmyMovementStep(),
        new BattleResolutionStep(),
        new OccupationSupplyStep(),
        new EventStep(),
    });
}

/// <summary>Base class for steps that are not implemented yet but must hold their slot.</summary>
public abstract class StubTickStep : ITickStep
{
    public abstract string Name { get; }
    public abstract int Order { get; }
    public virtual void Execute(in TickContext context) { }
}

public sealed class EconomyStep : StubTickStep
{
    public override string Name => "economy";
    public override int Order => 100;
}

public sealed class ProductionStep : StubTickStep
{
    public override string Name => "production";
    public override int Order => 200;
}

public sealed class ConstructionStep : StubTickStep
{
    public override string Name => "construction";
    public override int Order => 300;
}

public sealed class ResearchStep : StubTickStep
{
    public override string Name => "research";
    public override int Order => 400;
}

public sealed class DiplomacyStep : StubTickStep
{
    public override string Name => "diplomacy";
    public override int Order => 500;
}

public sealed class AiDecisionStep : StubTickStep
{
    public override string Name => "ai_decision";
    public override int Order => 600;
}

public sealed class ArmyMovementStep : StubTickStep
{
    public override string Name => "army_movement";
    public override int Order => 700;
}

public sealed class BattleResolutionStep : StubTickStep
{
    public override string Name => "battle_resolution";
    public override int Order => 800;
}

public sealed class OccupationSupplyStep : StubTickStep
{
    public override string Name => "occupation_supply";
    public override int Order => 900;
}

public sealed class EventStep : StubTickStep
{
    public override string Name => "events";
    public override int Order => 1000;
}
