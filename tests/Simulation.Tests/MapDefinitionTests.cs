namespace GrandStrategy.Simulation.Tests;

public class MapDefinitionTests
{
    private static MapDefinition LoadMap() => MapDefinition.Load(RepoPaths.MapDirectory);

    [Fact]
    public void LoadsEveryProvinceFromDefinitionCsv()
    {
        var map = LoadMap();
        Assert.True(map.ProvinceCount > 3000, $"expected a large world map, got {map.ProvinceCount} provinces");
        Assert.Equal(0, map.SeaProvince.Value);
        Assert.Equal(map.ProvinceCount + 1, map.Provinces.Count);

        var land = 0;
        foreach (var province in map.Provinces)
        {
            if (!province.IsLand) continue;
            land++;
            Assert.False(string.IsNullOrWhiteSpace(province.Name), $"province {province.Id} has no name");
            Assert.NotEqual(TerrainClass.Sea, province.Terrain);
        }
        Assert.True(land > 3000, $"expected thousands of land provinces, got {land}");
    }

    [Fact]
    public void EveryProvinceCountryTagResolvesToANation()
    {
        var map = LoadMap();
        Assert.True(map.Countries.Count > 150, $"expected a wide world of nations, got {map.Countries.Count}");
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var country in map.Countries)
        {
            Assert.True(tags.Add(country.Tag), $"duplicate country tag {country.Tag}");
            Assert.False(string.IsNullOrWhiteSpace(country.Name));
        }
        foreach (var province in map.Provinces)
        {
            if (!province.IsLand) continue;
            Assert.True(map.TryGetCountryIndex(province.CountryTag, out var index),
                $"province {province.Id} ({province.Name}) has unknown country tag '{province.CountryTag}'");
            Assert.True(index > 0);
        }
    }

    [Fact]
    public void LandAdjacencyIsSymmetricAndInRange()
    {
        var map = LoadMap();
        var edges = 0;
        for (var id = 1; id <= map.ProvinceCount; id++)
        {
            if (!map.IsLandProvince(id)) continue;
            foreach (var neighbour in map.LandNeighbors(id))
            {
                Assert.True(neighbour > 0 && neighbour <= map.ProvinceCount,
                    $"province {id} has out-of-range neighbour {neighbour}");
                Assert.NotEqual(id, neighbour);
                Assert.True(map.LandNeighbors(neighbour).Contains(id),
                    $"adjacency {id}->{neighbour} is not symmetric");
                edges++;
            }
        }
        Assert.True(edges > 5000, $"expected a connected world, got {edges / 2} land edges");
    }

    [Fact]
    public void SeaCrossingsReferenceDistinctLandProvinces()
    {
        var map = LoadMap();
        Assert.True(map.SeaLinks.Count > 0, "expected some straits/sea crossings in the world map");
        foreach (var link in map.SeaLinks)
        {
            Assert.NotEqual(link.A, link.B);
            Assert.True(map.IsLandProvince(link.A.Value));
            Assert.True(map.IsLandProvince(link.B.Value));
            Assert.True(link.GapPixels > 0);
        }
    }

    [Fact]
    public void NeighboursAreSortedForDeterminism()
    {
        var map = LoadMap();
        for (var id = 1; id <= map.ProvinceCount; id++)
        {
            var neighbours = map.LandNeighbors(id);
            for (var i = 1; i < neighbours.Length; i++)
            {
                Assert.True(neighbours[i - 1] < neighbours[i], $"neighbour list of {id} is not sorted");
            }
        }
    }
}
