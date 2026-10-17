using System.Text.Json;
using System.Text.Json.Serialization;

namespace GrandStrategy.Simulation;

/// <summary>Speed steps for the pausable clock. Index 0 is paused.</summary>
public enum GameSpeed
{
    Paused = 0,
    Speed1 = 1,
    Speed2 = 2,
    Speed3 = 3,
    Speed4 = 4,
    Speed5 = 5,
}

/// <summary>
/// All timing values come from data/content/clock.json — never hardcoded (spec §7: no balance
/// numbers in code, §2: data-driven).
/// </summary>
public sealed class ClockConfig
{
    public int SchemaVersion { get; init; }
    public int StartYear { get; init; }
    public int StartMonth { get; init; }
    public int StartDay { get; init; }
    public int StartHour { get; init; }
    public int HoursPerTick { get; init; }
    public IReadOnlyList<double> TicksPerRealSecond { get; init; } = Array.Empty<double>();
    public int MaxTicksPerAdvance { get; init; }

    public GameDate StartDate => GameDate.Create(StartYear, StartMonth, StartDay, StartHour);

    public int MaxSpeedIndex => TicksPerRealSecond.Count - 1;

    public static ClockConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("clock config not found", path);
        var dto = JsonSerializer.Deserialize<ClockConfigDto>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException($"{path} is not valid clock JSON");

        if (dto.SchemaVersion != 1)
            throw new InvalidDataException($"{path}: unsupported schema_version {dto.SchemaVersion}");
        if (dto.HoursPerTick <= 0)
            throw new InvalidDataException($"{path}: hours_per_tick must be > 0");
        if (dto.TicksPerRealSecond is null || dto.TicksPerRealSecond.Length < 2)
            throw new InvalidDataException($"{path}: ticks_per_real_second needs paused + at least one speed");
        if (dto.TicksPerRealSecond[0] != 0.0)
            throw new InvalidDataException($"{path}: ticks_per_real_second[0] must be 0 (paused)");
        for (var i = 1; i < dto.TicksPerRealSecond.Length; i++)
        {
            if (dto.TicksPerRealSecond[i] <= dto.TicksPerRealSecond[i - 1])
                throw new InvalidDataException($"{path}: speed steps must strictly increase");
        }
        if (dto.MaxTicksPerAdvance <= 0)
            throw new InvalidDataException($"{path}: max_ticks_per_advance must be > 0");

        return new ClockConfig
        {
            SchemaVersion = dto.SchemaVersion,
            StartYear = dto.StartDate.Year,
            StartMonth = dto.StartDate.Month,
            StartDay = dto.StartDate.Day,
            StartHour = dto.StartDate.Hour,
            HoursPerTick = dto.HoursPerTick,
            TicksPerRealSecond = dto.TicksPerRealSecond,
            MaxTicksPerAdvance = dto.MaxTicksPerAdvance,
        };
    }

    private sealed class ClockConfigDto
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; }
        [JsonPropertyName("start_date")] public DateDto StartDate { get; set; } = new();
        [JsonPropertyName("hours_per_tick")] public int HoursPerTick { get; set; } = 1;
        [JsonPropertyName("ticks_per_real_second")] public double[]? TicksPerRealSecond { get; set; }
        [JsonPropertyName("max_ticks_per_advance")] public int MaxTicksPerAdvance { get; set; } = 600;
    }

    private sealed class DateDto
    {
        [JsonPropertyName("year")] public int Year { get; set; } = 1936;
        [JsonPropertyName("month")] public int Month { get; set; } = 1;
        [JsonPropertyName("day")] public int Day { get; set; } = 1;
        [JsonPropertyName("hour")] public int Hour { get; set; }
    }
}

/// <summary>
/// Pausable, speed-adjustable clock, decoupled from rendering (spec §5).
/// Fixes the tick budget per frame so a hitch can never spiral into a freeze.
/// All mutations are integer-driven: determinism and save/load are unaffected by frame rate.
/// </summary>
public sealed class GameClock
{
    private readonly ClockConfig _config;
    private double _accumulator;

    public GameClock(ClockConfig config)
    {
        _config = config;
        Date = config.StartDate;
        Speed = GameSpeed.Paused;
        TickCount = 0;
    }

    public ClockConfig Config => _config;
    public GameDate Date { get; private set; }
    public long TickCount { get; private set; }
    public GameSpeed Speed { get; private set; }
    public int HoursPerTick => _config.HoursPerTick;

    /// <summary>Real-time seconds accumulated but not yet consumed as whole ticks.</summary>
    public double PendingSeconds => _accumulator;

    public void SetSpeed(GameSpeed speed)
    {
        if ((int)speed < 0 || (int)speed > _config.MaxSpeedIndex)
            throw new ArgumentOutOfRangeException(nameof(speed), speed, "speed step not configured");
        Speed = speed;
        if (speed == GameSpeed.Paused) _accumulator = 0.0;
    }

    public void Pause() => SetSpeed(GameSpeed.Paused);

    /// <summary>How many whole ticks the elapsed real time buys at the current speed.</summary>
    public int TicksFor(double realSeconds)
    {
        if (Speed == GameSpeed.Paused || realSeconds <= 0.0) return 0;
        var rate = _config.TicksPerRealSecond[(int)Speed];
        _accumulator += realSeconds * rate;
        var ticks = (int)Math.Floor(_accumulator);
        _accumulator -= ticks;
        return Math.Min(ticks, _config.MaxTicksPerAdvance);
    }

    /// <summary>Advances the calendar; call once per tick actually executed.</summary>
    public void AdvanceTicks(int count = 1)
    {
        if (count <= 0) return;
        TickCount += count;
        Date = Date.AddHours((long)count * HoursPerTick);
    }

    /// <summary>Restores clock state from a save file.</summary>
    public void Restore(GameDate date, long tickCount, GameSpeed speed)
    {
        Date = date;
        TickCount = tickCount;
        Speed = speed;
        _accumulator = 0.0;
    }
}
