namespace GrandStrategy.Simulation.Tests;

public class GameClockTests
{
    private static ClockConfig Config() => ClockConfig.Load(RepoPaths.ClockConfigPath);

    [Fact]
    public void ClockConfigComesFromDataAndDefinesFiveSpeedSteps()
    {
        var config = Config();
        Assert.Equal(1, config.SchemaVersion);
        Assert.Equal(1936, config.StartYear);
        Assert.Equal(1, config.StartMonth);
        Assert.Equal(1, config.StartDay);
        Assert.Equal(1, config.HoursPerTick);
        Assert.Equal(5, config.MaxSpeedIndex);
        Assert.Equal(0.0, config.TicksPerRealSecond[0]);
        Assert.True(config.TicksPerRealSecond[5] > config.TicksPerRealSecond[1]);
        Assert.True(config.MaxTicksPerAdvance > 0);
    }

    [Fact]
    public void PausedClockNeverAdvances()
    {
        var clock = new GameClock(Config());
        Assert.Equal(GameSpeed.Paused, clock.Speed);
        Assert.Equal(0, clock.TicksFor(100.0));
        clock.AdvanceTicks(0);
        Assert.Equal("1936-01-01 00:00", clock.Date.ToString());
        Assert.Equal(0, clock.TickCount);
    }

    [Fact]
    public void SpeedOneBuysOneTickPerRealSecond()
    {
        var clock = new GameClock(Config());
        clock.SetSpeed(GameSpeed.Speed1);
        Assert.Equal(0, clock.TicksFor(0.4));
        Assert.Equal(1, clock.TicksFor(0.7));   // 1.1 accumulated -> 1 whole tick
        Assert.Equal(1, clock.TicksFor(1.0));   // remainder carried over
    }

    [Fact]
    public void FasterSpeedsProduceMoreTicksForTheSameRealTime()
    {
        var config = Config();
        var slower = new GameClock(config);
        var faster = new GameClock(config);
        slower.SetSpeed(GameSpeed.Speed3);
        faster.SetSpeed(GameSpeed.Speed5);
        Assert.True(faster.TicksFor(2.0) > slower.TicksFor(2.0));
    }

    [Fact]
    public void AdvanceTicksMovesTheCalendarByHoursPerTick()
    {
        var config = Config();
        var clock = new GameClock(config);
        clock.AdvanceTicks(24);
        Assert.Equal(config.StartDate.AddHours(24), clock.Date);
        Assert.Equal(24, clock.TickCount);
    }

    [Fact]
    public void TickBudgetIsCappedSoAStallCannotFreezeTheGame()
    {
        var config = Config();
        var clock = new GameClock(config);
        clock.SetSpeed(GameSpeed.Speed5);
        var ticks = clock.TicksFor(1_000_000.0);
        Assert.Equal(config.MaxTicksPerAdvance, ticks);
    }

    [Fact]
    public void InvalidSpeedIsRejected()
    {
        var clock = new GameClock(Config());
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.SetSpeed((GameSpeed)99));
    }

    [Fact]
    public void RestoreRebuildsSavedClockState()
    {
        var clock = new GameClock(Config());
        var date = GameDate.Create(1941, 6, 22, 4);
        clock.Restore(date, 47_000, GameSpeed.Speed4);
        Assert.Equal(date, clock.Date);
        Assert.Equal(47_000, clock.TickCount);
        Assert.Equal(GameSpeed.Speed4, clock.Speed);
        Assert.Equal(0.0, clock.PendingSeconds);
    }
}
