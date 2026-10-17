namespace GrandStrategy.Simulation;

/// <summary>
/// Mutable simulation state: province ownership/control plus per-tick diagnostics.
/// Plain integer arrays keep this fast for thousands of provinces and trivially serialisable.
/// </summary>
public sealed class SimulationState
{
    private readonly Dictionary<string, long> _stepRuns = new(StringComparer.Ordinal);

    public SimulationState(MapDefinition map)
    {
        Map = map;
        Owner = new int[map.ProvinceCount + 1];
        Controller = new int[map.ProvinceCount + 1];
    }

    public MapDefinition Map { get; }

    /// <summary>Country index that owns each province; 0 = unowned / sea.</summary>
    public int[] Owner { get; }

    /// <summary>Country index that controls each province (differs under occupation).</summary>
    public int[] Controller { get; }

    /// <summary>Province -> nation index, derived from the map's country tags.</summary>
    public static SimulationState CreateFromMap(MapDefinition map)
    {
        var state = new SimulationState(map);
        foreach (var province in map.Provinces)
        {
            if (!province.IsLand) continue;
            var index = 0;
            if (!string.IsNullOrEmpty(province.CountryTag) && map.TryGetCountryIndex(province.CountryTag, out var found))
            {
                index = found;
            }
            state.Owner[province.Id.Value] = index;
            state.Controller[province.Id.Value] = index;
        }
        return state;
    }

    public int OwnerOf(int provinceId) => provinceId > 0 && provinceId < Owner.Length ? Owner[provinceId] : 0;
    public int ControllerOf(int provinceId) => provinceId > 0 && provinceId < Controller.Length ? Controller[provinceId] : 0;

    public void SetOwner(int provinceId, int countryIndex)
    {
        if (provinceId <= 0 || provinceId >= Owner.Length)
            throw new ArgumentOutOfRangeException(nameof(provinceId));
        Owner[provinceId] = countryIndex;
    }

    public void SetController(int provinceId, int countryIndex)
    {
        if (provinceId <= 0 || provinceId >= Controller.Length)
            throw new ArgumentOutOfRangeException(nameof(provinceId));
        Controller[provinceId] = countryIndex;
    }

    /// <summary>How many provinces a nation currently owns (debug / AI / UI convenience).</summary>
    public int CountOwned(int countryIndex)
    {
        var count = 0;
        foreach (var owner in Owner)
        {
            if (owner == countryIndex) count++;
        }
        return count;
    }

    // ---------------------------------------------------------------- diagnostics

    public void RecordStepRun(string stepName)
    {
        _stepRuns.TryGetValue(stepName, out var current);
        _stepRuns[stepName] = current + 1;
    }

    public long StepRunCount(string stepName) => _stepRuns.TryGetValue(stepName, out var value) ? value : 0;

    public IReadOnlyDictionary<string, long> StepRuns => _stepRuns;

    // ---------------------------------------------------------------- determinism

    /// <summary>
    /// Order-sensitive FNV-1a hash of the saved state. Two runs with identical inputs must
    /// produce identical checksums (spec §5, §7).
    /// </summary>
    public ulong Checksum()
    {
        var hash = 14695981039346656037UL;
        foreach (var value in Owner)
        {
            hash = Mix(hash, (uint)value);
        }
        foreach (var value in Controller)
        {
            hash = Mix(hash, (uint)value);
        }
        return hash;
    }

    private static ulong Mix(ulong hash, uint value)
    {
        hash ^= value;
        return hash * 1099511628211UL;
    }
}
