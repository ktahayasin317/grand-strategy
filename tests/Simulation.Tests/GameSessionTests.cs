namespace GrandStrategy.Simulation.Tests;

public class GameSessionTests
{
    private static MapDefinition Map() => MapDefinition.Load(RepoPaths.MapDirectory);
    private static ClockConfig Clock() => ClockConfig.Load(RepoPaths.ClockConfigPath);
    private static GameSession NewSession() => GameSession.CreateNew(Map(), Clock());

    [Fact]
    public void NewSessionStartsAtTheConfiguredDateAndAssignsOwnershipFromTheMap()
    {
        var session = NewSession();
        Assert.Equal(GameDate.Create(1936, 1, 1, 0), session.Clock.Date);
        Assert.Equal(0, session.Clock.TickCount);

        var berlin = FindProvinceOwnedBy(session, "DEU");
        Assert.True(berlin > 0);
        Assert.Equal(session.State.OwnerOf(berlin), session.State.ControllerOf(berlin));
    }

    [Fact]
    public void AdvanceIsFrameRateIndependentAndConvertsSecondsToTicks()
    {
        var session = NewSession();
        session.Clock.SetSpeed(GameSpeed.Speed1);

        Assert.Equal(0, session.Advance(0.1));
        Assert.Equal(1, session.Advance(0.95));
        Assert.Equal(1, session.Clock.TickCount);
        Assert.Equal(GameDate.Create(1936, 1, 1, 1), session.Clock.Date);
    }

    [Fact]
    public void TwentyFourTicksAdvanceExactlyOneDay()
    {
        var session = NewSession();
        session.RunTicks(24);
        Assert.Equal("1936-01-02 00:00", session.Clock.Date.ToString());
        Assert.Equal(24, session.Clock.TickCount);
    }

    [Fact]
    public void SaveLoadRoundTripsToIdenticalState()
    {
        var session = NewSession();
        session.Clock.SetSpeed(GameSpeed.Speed3);
        session.RunTicks(48);

        var province = FindProvinceOwnedBy(session, "FRA");
        var germany = 0;
        Assert.True(Map().TryGetCountryIndex("DEU", out germany));
        Assert.True(session.Submit(new SetProvinceOwnerCommand(province, germany)).Success);

        var path = RepoPaths.TempFile("roundtrip.sav");
        session.Save(path);

        var loaded = GameSession.Load(path, Map(), Clock());
        Assert.Equal(session.State.Checksum(), loaded.State.Checksum());
        Assert.Equal(session.Clock.Date, loaded.Clock.Date);
        Assert.Equal(session.Clock.TickCount, loaded.Clock.TickCount);
        Assert.Equal(session.Clock.Speed, loaded.Clock.Speed);
        Assert.Equal(0, loaded.State.StepRunCount("economy")); // diagnostics are not state
    }

    [Fact]
    public void LoadingAnUnsupportedSaveSchemaFailsLoudly()
    {
        var session = NewSession();
        var path = RepoPaths.TempFile("bad-schema.sav");
        session.Save(path);
        var json = File.ReadAllText(path).Replace("\"schema_version\": 1", "\"schema_version\": 999");
        File.WriteAllText(path, json);

        var error = Assert.Throws<InvalidDataException>(
            () => GameSession.Load(path, Map(), Clock()));
        Assert.Contains("schema_version", error.Message);
    }

    [Fact]
    public void DeterministicTicksProduceIdenticalState()
    {
        var first = NewSession();
        var second = NewSession();
        first.Clock.SetSpeed(GameSpeed.Speed5);
        second.Clock.SetSpeed(GameSpeed.Speed5);

        first.RunTicks(200);
        second.RunTicks(200);

        Assert.Equal(first.State.Checksum(), second.State.Checksum());
        Assert.Equal(first.Clock.Date, second.Clock.Date);
        Assert.Equal(first.Clock.TickCount, second.Clock.TickCount);
    }

    [Fact]
    public void CommandsAreValidatedBeforeMutatingState()
    {
        var session = NewSession();
        var before = session.State.Checksum();
        var germany = 0;
        Assert.True(Map().TryGetCountryIndex("DEU", out germany));

        Assert.False(session.Submit(new SetProvinceOwnerCommand(0, germany)).Success);          // sea id
        Assert.False(session.Submit(new SetProvinceOwnerCommand(-5, germany)).Success);         // bad id
        Assert.False(session.Submit(new SetProvinceOwnerCommand(1, 99_999)).Success);           // bad country
        Assert.Equal(before, session.State.Checksum());

        var province = FindProvinceOwnedBy(session, "FRA");
        Assert.True(session.Submit(new SetProvinceOwnerCommand(province, germany)).Success);
        Assert.Equal(germany, session.State.OwnerOf(province));
    }

    [Fact]
    public void OccupationCanDifferFromOwnership()
    {
        var session = NewSession();
        var province = FindProvinceOwnedBy(session, "POL");
        var germany = 0;
        Assert.True(Map().TryGetCountryIndex("DEU", out germany));
        var originalOwner = session.State.OwnerOf(province);

        Assert.True(session.Submit(new SetProvinceControllerCommand(province, germany)).Success);
        Assert.Equal(originalOwner, session.State.OwnerOf(province));
        Assert.Equal(germany, session.State.ControllerOf(province));
    }

    private static int FindProvinceOwnedBy(GameSession session, string tag)
    {
        if (!session.Map.TryGetCountryIndex(tag, out var index)) return 0;
        for (var id = 1; id <= session.Map.ProvinceCount; id++)
        {
            if (session.Map.IsLandProvince(id) && session.State.OwnerOf(id) == index) return id;
        }
        return 0;
    }
}
