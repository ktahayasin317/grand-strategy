namespace GrandStrategy.Simulation.Tests;

public class TickPipelineTests
{
    private static readonly string[] ExpectedOrder =
    {
        "economy", "production", "construction", "research", "diplomacy",
        "ai_decision", "army_movement", "battle_resolution", "occupation_supply", "events",
    };

    [Fact]
    public void DefaultPipelineHasTheDocumentedFixedOrder()
    {
        var pipeline = TickPipeline.CreateDefault();
        Assert.Equal(ExpectedOrder, pipeline.Steps.Select(s => s.Name).ToArray());
        for (var i = 1; i < pipeline.Steps.Count; i++)
        {
            Assert.True(pipeline.Steps[i].Order > pipeline.Steps[i - 1].Order);
        }
    }

    [Fact]
    public void DuplicateOrderOrNameIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => new TickPipeline(new ITickStep[]
        {
            new EconomyStep(),
            new FakeStep("economy_clone", 100),
        }));
        Assert.Throws<InvalidOperationException>(() => new TickPipeline(new ITickStep[]
        {
            new FakeStep("economy", 150),
            new EconomyStep(),
        }));
    }

    [Fact]
    public void EveryStepRunsExactlyOncePerTick()
    {
        var session = GameSession.CreateNew(MapDefinition.Load(RepoPaths.MapDirectory),
            ClockConfig.Load(RepoPaths.ClockConfigPath));
        session.RunTicks(7);
        foreach (var step in session.Pipeline.Steps)
        {
            Assert.Equal(7, session.State.StepRunCount(step.Name));
        }
    }

    [Fact]
    public void StepsExecuteInRegisteredOrderNotInsertionOrder()
    {
        var log = new List<string>();
        var pipeline = new TickPipeline(new ITickStep[]
        {
            new RecordingStep("third", 300, log),
            new RecordingStep("first", 100, log),
            new RecordingStep("second", 200, log),
        });
        var map = MapDefinition.Load(RepoPaths.MapDirectory);
        var state = SimulationState.CreateFromMap(map);
        var context = new TickContext(state, GameDate.Create(1936, 1, 1, 0), 1);
        pipeline.Run(in context);
        Assert.Equal(new[] { "first", "second", "third" }, log);
    }

    private sealed class FakeStep : ITickStep
    {
        public FakeStep(string name, int order)
        {
            Name = name;
            Order = order;
        }

        public string Name { get; }
        public int Order { get; }
        public void Execute(in TickContext context) { }
    }

    private sealed class RecordingStep : ITickStep
    {
        private readonly List<string> _log;

        public RecordingStep(string name, int order, List<string> log)
        {
            Name = name;
            Order = order;
            _log = log;
        }

        public string Name { get; }
        public int Order { get; }
        public void Execute(in TickContext context) => _log.Add(Name);
    }
}
