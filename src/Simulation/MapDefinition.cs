using System.Globalization;
using System.Text.Json;

namespace GrandStrategy.Simulation;

public sealed record ProvinceRecord(
    ProvinceId Id,
    string Name,
    string LocalName,
    string CountryTag,
    TerrainClass Terrain,
    bool IsLand);

public sealed record CountryRecord(
    int Index,
    string Tag,
    string Name,
    byte Red,
    byte Green,
    byte Blue,
    Ideology Ideology);

/// <summary>A non-contiguous link between two land provinces (strait, crossing, canal).</summary>
public sealed record SeaLink(ProvinceId A, ProvinceId B, int GapPixels);

/// <summary>
/// Immutable map data: the province blocks, the nation table and the adjacency graphs.
/// Loaded from data/map/ — the same files the Godot view renders, so data and simulation
/// can never disagree (single source of truth, spec §7).
/// </summary>
public sealed class MapDefinition
{
    private readonly int[] _neighborStart;   // CSR offsets, length provinceCount + 2
    private readonly int[] _neighborList;    // neighbour province ids
    private readonly Dictionary<string, int> _countryIndexByTag = new(StringComparer.Ordinal);

    public string MapDirectory { get; }
    public string Projection { get; }
    public int Width { get; }
    public int Height { get; }
    public ProvinceId SeaProvince { get; }
    public int ProvinceCount { get; }
    public IReadOnlyList<ProvinceRecord> Provinces { get; }
    public IReadOnlyList<CountryRecord> Countries { get; }
    public IReadOnlyList<SeaLink> SeaLinks { get; }

    /// <summary>Every province that has at least one land neighbour, in id order.</summary>
    public IEnumerable<ProvinceId> LandProvinces
    {
        get
        {
            foreach (var p in Provinces)
            {
                if (p.IsLand) yield return p.Id;
            }
        }
    }

    private MapDefinition(
        string mapDirectory, string projection, int width, int height, ProvinceId seaProvince,
        IReadOnlyList<ProvinceRecord> provinces,
        IReadOnlyList<CountryRecord> countries,
        IReadOnlyList<SeaLink> seaLinks,
        int[] neighborStart, int[] neighborList)
    {
        MapDirectory = mapDirectory;
        Projection = projection;
        Width = width;
        Height = height;
        SeaProvince = seaProvince;
        Provinces = provinces;
        Countries = countries;
        SeaLinks = seaLinks;
        ProvinceCount = provinces.Count - 1; // index 0 is the sea placeholder
        _neighborStart = neighborStart;
        _neighborList = neighborList;
        foreach (var c in countries)
        {
            _countryIndexByTag[c.Tag] = c.Index;
        }
    }

    /// <summary>Land neighbours of a province, in ascending id order.</summary>
    public ReadOnlySpan<int> LandNeighbors(int provinceId)
    {
        if (provinceId <= 0 || provinceId >= _neighborStart.Length - 1) return ReadOnlySpan<int>.Empty;
        var start = _neighborStart[provinceId];
        var end = _neighborStart[provinceId + 1];
        return new ReadOnlySpan<int>(_neighborList, start, end - start);
    }

    public bool TryGetCountryIndex(string tag, out int index) => _countryIndexByTag.TryGetValue(tag, out index);

    public CountryRecord Country(int index) => Countries[index];

    public ProvinceRecord Province(int id) => Provinces[id];

    public bool IsLandProvince(int id) => id > 0 && id < Provinces.Count && Provinces[id].IsLand;

    // ---------------------------------------------------------------- loading

    public static MapDefinition Load(string mapDirectory)
    {
        if (string.IsNullOrWhiteSpace(mapDirectory))
            throw new ArgumentException("map directory must be provided", nameof(mapDirectory));
        mapDirectory = Path.GetFullPath(mapDirectory);
        var metaPath = Path.Combine(mapDirectory, "map_meta.json");
        if (!File.Exists(metaPath))
            throw new FileNotFoundException("map_meta.json not found; run tools/mapgen/build_map.py", metaPath);

        using var metaDoc = JsonDocument.Parse(File.ReadAllText(metaPath));
        var root = metaDoc.RootElement;
        var mapEl = root.GetProperty("map");
        var width = mapEl.GetProperty("width").GetInt32();
        var height = mapEl.GetProperty("height").GetInt32();
        var projection = mapEl.TryGetProperty("projection", out var proj) ? proj.GetString() ?? "" : "";
        var seaId = mapEl.GetProperty("sea_province_id").GetInt32();
        var provinceCount = root.GetProperty("counts").GetProperty("provinces").GetInt32();

        var provinces = LoadProvinces(Path.Combine(mapDirectory, "definition.csv"), provinceCount, seaId);
        var countries = LoadCountries(Path.Combine(mapDirectory, "nations.csv"));
        var adjacency = LoadLandAdjacency(Path.Combine(mapDirectory, "land_adjacency.csv"), provinceCount);
        var seaLinks = LoadSeaLinks(Path.Combine(mapDirectory, "adjacencies.csv"));

        var (start, list) = BuildCsr(adjacency, provinceCount);
        return new MapDefinition(mapDirectory, projection, width, height, new ProvinceId(seaId),
            provinces, countries, seaLinks, start, list);
    }

    private static List<ProvinceRecord> LoadProvinces(string path, int provinceCount, int seaId)
    {
        var rows = Csv.ReadRows(path);
        if (rows.Count < 2) throw new InvalidDataException($"{path} has no province rows");

        var provinces = new List<ProvinceRecord>(provinceCount + 1);
        for (var i = 0; i <= provinceCount; i++)
        {
            provinces.Add(new ProvinceRecord(new ProvinceId(i), "", "", "", TerrainClass.Sea, false));
        }

        var header = rows[0];
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Length < 4) continue;
            var id = int.Parse(row[header.IndexOf("id")], CultureInfo.InvariantCulture);
            if (id <= 0 || id > provinceCount || id == seaId)
            {
                throw new InvalidDataException($"definition.csv province id {id} out of range 1..{provinceCount}");
            }
            var terrainText = Csv.Field(row, header, "terrain", "plains");
            if (!Enum.TryParse<TerrainClass>(terrainText, ignoreCase: true, out var terrain))
            {
                throw new InvalidDataException($"definition.csv province {id} has unknown terrain '{terrainText}'");
            }
            provinces[id] = new ProvinceRecord(
                new ProvinceId(id),
                Csv.Field(row, header, "name", ""),
                Csv.Field(row, header, "local_name", ""),
                Csv.Field(row, header, "country", ""),
                terrain,
                IsLand: Csv.Field(row, header, "is_land", "1") == "1");
        }
        return provinces;
    }

    private static List<CountryRecord> LoadCountries(string path)
    {
        var rows = Csv.ReadRows(path);
        if (rows.Count < 2) throw new InvalidDataException($"{path} has no nation rows");
        var header = rows[0];
        var countries = new List<CountryRecord>(rows.Count - 1);
        var index = 0;
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var tag = Csv.Field(row, header, "tag", "");
            if (string.IsNullOrEmpty(tag)) continue;
            index++;
            if (!Enum.TryParse<Ideology>(Csv.Field(row, header, "ideology", "neutral"), true, out var ideology))
            {
                ideology = Ideology.Neutral;
            }
            countries.Add(new CountryRecord(
                index,
                tag,
                Csv.Field(row, header, "name", tag),
                Csv.ParseByte(row, header, "color_r"),
                Csv.ParseByte(row, header, "color_g"),
                Csv.ParseByte(row, header, "color_b"),
                ideology));
        }
        return countries;
    }

    private static List<(int A, int B)> LoadLandAdjacency(string path, int provinceCount)
    {
        var rows = Csv.ReadRows(path);
        var result = new List<(int, int)>(rows.Count);
        if (rows.Count < 2) return result;
        var header = rows[0];
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var a = Csv.ParseInt(row, header, "a");
            var b = Csv.ParseInt(row, header, "b");
            if (a <= 0 || b <= 0 || a > provinceCount || b > provinceCount || a == b)
            {
                throw new InvalidDataException($"invalid land adjacency row {r + 1}: {a},{b}");
            }
            result.Add((Math.Min(a, b), Math.Max(a, b)));
        }
        return result;
    }

    private static List<SeaLink> LoadSeaLinks(string path)
    {
        var rows = Csv.ReadRows(path);
        var result = new List<SeaLink>();
        if (rows.Count < 2) return result;
        var header = rows[0];
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var a = Csv.ParseInt(row, header, "a");
            var b = Csv.ParseInt(row, header, "b");
            var gap = Csv.ParseInt(row, header, "gap_px");
            if (a <= 0 || b <= 0 || a == b) continue;
            result.Add(new SeaLink(new ProvinceId(a), new ProvinceId(b), gap));
        }
        return result;
    }

    /// <summary>Compressed sparse row adjacency: O(1) neighbour lookup without boxing.</summary>
    private static (int[] Start, int[] List) BuildCsr(List<(int A, int B)> edges, int provinceCount)
    {
        var counts = new int[provinceCount + 2];
        foreach (var (a, b) in edges)
        {
            counts[a]++;
            counts[b]++;
        }
        var start = new int[provinceCount + 2];
        var running = 0;
        for (var i = 0; i <= provinceCount; i++)
        {
            start[i] = running;
            running += counts[i];
        }
        start[provinceCount + 1] = running;
        var cursor = new int[provinceCount + 2];
        Array.Copy(start, cursor, start.Length);
        var list = new int[edges.Count * 2];
        foreach (var (a, b) in edges)
        {
            list[cursor[a]++] = b;
            list[cursor[b]++] = a;
        }
        for (var i = 1; i < provinceCount + 1; i++)
        {
            var s = start[i];
            var e = start[i + 1];
            if (e - s <= 1) continue;
            Array.Sort(list, s, e - s);
        }
        return (start, list);
    }
}

internal static class Csv
{
    public static List<string[]> ReadRows(string path)
    {
        var rows = new List<string[]>();
        if (!File.Exists(path)) return rows;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            rows.Add(line.Split(';'));
        }
        return rows;
    }

    public static string Field(string[] row, string[] header, string column, string fallback)
    {
        var idx = Array.IndexOf(header, column);
        return idx >= 0 && idx < row.Length ? row[idx].Trim() : fallback;
    }

    public static int ParseInt(string[] row, string[] header, string column, int fallback = 0)
    {
        var text = Field(row, header, column, "");
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    public static byte ParseByte(string[] row, string[] header, string column, byte fallback = 128)
    {
        var value = ParseInt(row, header, column, fallback);
        return (byte)Math.Clamp(value, 0, 255);
    }
}
