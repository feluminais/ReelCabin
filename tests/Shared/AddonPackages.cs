using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReelCabin.Addons;

namespace ReelCabin.Tests;

/// <summary>Packs the test module (<c>tests/ReelCabin.TestAddon</c>), which is copied beside the tests that load it.</summary>
internal static class AddonPackages
{
    /// <param name="folder">Where the package is written, under a name of its own.</param>
    /// <param name="behaviour">What the module does (see <c>FakeModule</c>).</param>
    /// <param name="edit">Changes the manifest.</param>
    /// <param name="extra">The name of one more file in the package.</param>
    public static string Pack(string folder, string behaviour, Action<JsonObject>? edit = null, string? extra = null)
    {
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}.rcmod");
        var manifest = new JsonObject
        {
            ["id"] = "test",
            ["name"] = "Test module",
            ["version"] = "1.2.0",
            ["apiVersion"] = AddonApi.Version,
            ["description"] = "For the tests",
            ["entryAssembly"] = "ReelCabin.TestAddon.dll",
        };
        edit?.Invoke(manifest);

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Write(zip, "manifest.json", manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Write(zip, "behaviour.txt", behaviour);
        if (extra is not null) Write(zip, extra, "extra");
        zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "TestAddon", "ReelCabin.TestAddon.dll"), "ReelCabin.TestAddon.dll");
        return path;
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(text);
    }
}
