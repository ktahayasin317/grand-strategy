namespace GrandStrategy.Simulation;

/// <summary>
/// Stable identity of a province block. Ids never change after map generation; names are labels.
/// Id 0 is the implicit sea / no-province value.
/// </summary>
public readonly record struct ProvinceId(int Value) : IComparable<ProvinceId>
{
    public static readonly ProvinceId Sea = new(0);

    public bool IsSea => Value <= 0;
    public bool IsLand => Value > 0;

    public int CompareTo(ProvinceId other) => Value.CompareTo(other.Value);
    public override string ToString() => Value.ToString();
}

/// <summary>Stable identity of a nation. 0 means "no nation" (sea, unowned).</summary>
public readonly record struct CountryId(int Value) : IComparable<CountryId>
{
    public static readonly CountryId None = new(0);

    public bool IsNone => Value <= 0;

    public int CompareTo(CountryId other) => Value.CompareTo(other.Value);
    public override string ToString() => Value.ToString();
}

/// <summary>
/// The four ideologies every nation has (spec §6.5). The focus tree is shared;
/// only ideology gates which branches are reachable.
/// </summary>
public enum Ideology
{
    Neutral = 0,
    Fascist = 1,
    Democratic = 2,
    Communist = 3,
    Monarchist = 4,
}

/// <summary>Terrain class assigned per province by the map generator.</summary>
public enum TerrainClass
{
    Sea = 0,
    Plains = 1,
    Forest = 2,
    Taiga = 3,
    Desert = 4,
    Mountain = 5,
    Tundra = 6,
    Marsh = 7,
}
