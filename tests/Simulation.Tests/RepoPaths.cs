namespace GrandStrategy.Simulation.Tests;

/// <summary>Locates the repository root so tests can read the generated data files.</summary>
public static class RepoPaths
{
    private static readonly Lazy<string> RootLazy = new(FindRoot);

    public static string Root => RootLazy.Value;
    public static string MapDirectory => Path.Combine(Root, "data", "map");
    public static string ClockConfigPath => Path.Combine(Root, "data", "content", "clock.json");

    public static string TempFile(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "gs-tests");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "data", "map", "map_meta.json")) &&
                File.Exists(Path.Combine(dir.FullName, "data", "content", "clock.json")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "repository root not found from " + AppContext.BaseDirectory +
            " (expected data/map/map_meta.json)");
    }
}
