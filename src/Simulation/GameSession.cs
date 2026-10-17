using System.Text.Json;
using System.Text.Json.Serialization;

namespace GrandStrategy.Simulation;

/// <summary>
/// The headless game session: map data + state + clock + tick pipeline + command validation.
/// No Godot types, no scene tree — this is what unit tests and the (future) Godot host drive.
/// </summary>
public sealed class GameSession
{
    public const int SaveSchemaVersion = 1;

    private static readonly JsonSerializerOptions SaveJson = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public GameSession(MapDefinition map, ClockConfig clockConfig, TickPipeline pipeline)
    {
        Map = map;
        Clock = new GameClock(clockConfig);
        State = SimulationState.CreateFromMap(map);
        Pipeline = pipeline;
        Commands = new CommandProcessor(State);
    }

    public MapDefinition Map { get; }
    public SimulationState State { get; }
    public GameClock Clock { get; }
    public TickPipeline Pipeline { get; }
    public CommandProcessor Commands { get; }

    public static GameSession CreateNew(MapDefinition map, ClockConfig clockConfig, TickPipeline? pipeline = null)
        => new(map, clockConfig, pipeline ?? TickPipeline.CreateDefault());

    /// <summary>
    /// Frame-rate independent advance: real elapsed seconds are converted to whole ticks.
    /// Returns how many ticks were executed.
    /// </summary>
    public int Advance(double realSeconds)
    {
        var ticks = Clock.TicksFor(realSeconds);
        RunTicks(ticks);
        return ticks;
    }

    /// <summary>Executes N ticks. The clock date advances before each tick's steps run.</summary>
    public void RunTicks(int count)
    {
        for (var i = 0; i < count; i++)
        {
            Clock.AdvanceTicks();
            var context = new TickContext(State, Clock.Date, Clock.TickCount);
            Pipeline.Run(in context);
        }
    }

    public CommandResult Submit(ICommand command) => Commands.Apply(command);

    // ---------------------------------------------------------------- save / load

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var dto = new SaveDto
        {
            SchemaVersion = SaveSchemaVersion,
            Map = new MapDto
            {
                ProvinceCount = Map.ProvinceCount,
                Width = Map.Width,
                Height = Map.Height,
                Projection = Map.Projection,
            },
            DateTotalHours = Clock.Date.TotalHours,
            TickCount = Clock.TickCount,
            Speed = (int)Clock.Speed,
            Owner = State.Owner,
            Controller = State.Controller,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(dto, SaveJson));
    }

    /// <summary>
    /// Loads a save into a fresh session. A schema mismatch fails loudly instead of silently
    /// defaulting (spec §8), and so does a save produced for a different map.
    /// </summary>
    public static GameSession Load(string path, MapDefinition map, ClockConfig clockConfig, TickPipeline? pipeline = null)
    {
        var dto = JsonSerializer.Deserialize<SaveDto>(File.ReadAllText(path), SaveJson)
            ?? throw new InvalidDataException($"{path}: empty save file");
        if (dto.SchemaVersion != SaveSchemaVersion)
            throw new InvalidDataException(
                $"{path}: save schema_version {dto.SchemaVersion} is not supported (expected {SaveSchemaVersion})");
        if (dto.Map.ProvinceCount != map.ProvinceCount || dto.Map.Width != map.Width || dto.Map.Height != map.Height)
            throw new InvalidDataException(
                $"{path}: save was written for a different map " +
                $"({dto.Map.Width}x{dto.Map.Height}, {dto.Map.ProvinceCount} provinces)");
        if (dto.Owner.Length != map.ProvinceCount + 1 || dto.Controller.Length != map.ProvinceCount + 1)
            throw new InvalidDataException($"{path}: ownership arrays do not match the map");

        var session = new GameSession(map, clockConfig, pipeline ?? TickPipeline.CreateDefault());
        Array.Copy(dto.Owner, session.State.Owner, dto.Owner.Length);
        Array.Copy(dto.Controller, session.State.Controller, dto.Controller.Length);
        session.Clock.Restore(new GameDate(dto.DateTotalHours), dto.TickCount, (GameSpeed)dto.Speed);
        return session;
    }

    private sealed class SaveDto
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; }
        [JsonPropertyName("map")] public MapDto Map { get; set; } = new();
        [JsonPropertyName("date_total_hours")] public long DateTotalHours { get; set; }
        [JsonPropertyName("tick_count")] public long TickCount { get; set; }
        [JsonPropertyName("speed")] public int Speed { get; set; }
        [JsonPropertyName("owner")] public int[] Owner { get; set; } = Array.Empty<int>();
        [JsonPropertyName("controller")] public int[] Controller { get; set; } = Array.Empty<int>();
    }

    private sealed class MapDto
    {
        [JsonPropertyName("province_count")] public int ProvinceCount { get; set; }
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }
        [JsonPropertyName("projection")] public string Projection { get; set; } = "";
    }
}
