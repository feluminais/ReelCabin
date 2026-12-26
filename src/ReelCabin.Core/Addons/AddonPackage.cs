using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReelCabin.Addons;
using ReelCabin.Core.Updates;

namespace ReelCabin.Core.Addons;

/// <summary>What <c>manifest.json</c> in a package says.</summary>
/// <param name="Id">Small letters, digits and dashes. It names the module's files and settings.</param>
/// <param name="ApiVersion">The <see cref="AddonApi.Version"/> it was built for.</param>
/// <param name="MinAppVersion">The oldest app it works with, or null for any.</param>
/// <param name="EntryAssembly">The DLL in the package that holds its <see cref="IAddon"/>.</param>
public sealed record AddonManifest(
    string Id, string Name, string Version, int ApiVersion, string EntryAssembly, string? Description = null, string? MinAppVersion = null);

/// <summary>Why a module is not running.</summary>
public enum AddonProblem
{
    None,

    /// <summary>The package is damaged, or not a module.</summary>
    Broken,

    NeedsNewerApp,

    /// <summary>It was built for contracts this app no longer has.</summary>
    TooOld,

    /// <summary>Another package holds the same module.</summary>
    Duplicate,

    /// <summary>It didn't start, or failed while running.</summary>
    Crashed,
}

/// <summary>A package that can't be used as it is.</summary>
public sealed class AddonPackageException(AddonProblem problem, Exception? inner = null)
    : Exception($"The module can't be used: {problem}.", inner)
{
    public AddonProblem Problem { get; } = problem;
}

/// <summary>A package file and what it says of itself. Reading it runs nothing of it.</summary>
/// <param name="Sha256">Of the whole file, in small letters. What a person allowed is this and nothing else.</param>
public sealed partial record AddonPackage(string Path, AddonManifest Manifest, string Sha256, long SizeBytes)
{
    public const string Extension = ".rcmod";

    private const string ManifestName = "manifest.json";
    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxFiles = 2_000;
    private const long MaxUnpackedBytes = 1L << 30;
    private const int MaxText = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The names Windows gives to devices, whatever the extension or the folder.</summary>
    private static readonly HashSet<string> Devices = new(
        ["con", "prn", "aux", "nul", .. Enumerable.Range(0, 10).SelectMany(n => new[] { $"com{n}", $"lpt{n}" })],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads and checks a package without unpacking it.</summary>
    /// <exception cref="AddonPackageException">It is no module, or one of its names is not a plain path inside the package.</exception>
    public static AddonPackage Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var hash = Convert.ToHexStringLower(SHA256.HashData(file));
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            return new AddonPackage(path, ManifestOf(zip), hash, file.Length);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new AddonPackageException(AddonProblem.Broken, e);
        }
    }

    /// <summary>What keeps this package from running in this app, or <see cref="AddonProblem.None"/>.</summary>
    public AddonProblem ProblemIn(string appVersion)
    {
        if (Manifest.ApiVersion > AddonApi.Version) return AddonProblem.NeedsNewerApp;
        if (Manifest.ApiVersion < AddonApi.Version) return AddonProblem.TooOld;

        return ReleaseVersion.Parse(Manifest.MinAppVersion) is { } wanted && ReleaseVersion.Parse(appVersion) is { } app && wanted.IsNewerThan(app)
            ? AddonProblem.NeedsNewerApp
            : AddonProblem.None;
    }

    /// <summary>Unpacks into <paramref name="folder"/>, which appears whole or not at all.</summary>
    /// <exception cref="AddonPackageException">The file is not the one that was read, or does not unpack.</exception>
    public void Unpack(string folder)
    {
        var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(folder))!;
        var half = System.IO.Path.Combine(parent, $".new-{Guid.NewGuid():N}");
        Directory.CreateDirectory(half);
        try
        {
            using (var file = File.OpenRead(Path))
            {
                if (Convert.ToHexStringLower(SHA256.HashData(file)) != Sha256) throw new AddonPackageException(AddonProblem.Broken);

                file.Position = 0;
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                Extract(zip, half);
            }

            Directory.Move(half, folder);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new AddonPackageException(AddonProblem.Broken, e);
        }
        finally
        {
            if (Directory.Exists(half)) Directory.Delete(half, recursive: true);
        }
    }

    private static AddonManifest ManifestOf(ZipArchive zip)
    {
        CheckNames(zip);
        var entry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("No manifest.");
        if (entry.Length > MaxManifestBytes) throw new InvalidDataException("The manifest is too long.");

        // Read by its real length, which the zip's own header may understate.
        using var text = entry.Open();
        var bytes = new byte[MaxManifestBytes + 1];
        var length = text.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > MaxManifestBytes) throw new InvalidDataException("The manifest is too long.");

        var manifest = JsonSerializer.Deserialize<AddonManifest>(bytes.AsSpan(0, length), Json);
        if (manifest is null || manifest.Id is null || !Id().IsMatch(manifest.Id) || Devices.Contains(manifest.Id)
            || !IsText(manifest.Name) || !IsText(manifest.Version) || manifest.Description?.Length > MaxText
            || manifest.EntryAssembly is null || !manifest.EntryAssembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || manifest.EntryAssembly.Contains('/') || zip.GetEntry(manifest.EntryAssembly) is null)
        {
            throw new InvalidDataException("The manifest does not describe a module.");
        }

        return manifest;
    }

    private static bool IsText(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= MaxText && !value.Any(char.IsControl);

    private static void CheckNames(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxFiles) throw new InvalidDataException("Too many files.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.TrimEnd('/');
            if (name.Length is 0 or > MaxText || !name.Split('/').All(IsPlainName) || !seen.Add(name))
            {
                throw new InvalidDataException("A name in the package is not a plain path.");
            }
        }
    }

    // Windows drops a name's last dots and spaces, and gives ":" and the device names a meaning of their own.
    private static bool IsPlainName(string part) =>
        part.Length > 0 && part[^1] is not ('.' or ' ') && part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0
        && !Devices.Contains(part.Split('.')[0].TrimEnd());

    private static void Extract(ZipArchive zip, string folder)
    {
        CheckNames(zip);
        var root = System.IO.Path.GetFullPath(folder) + System.IO.Path.DirectorySeparatorChar;
        var left = MaxUnpackedBytes;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;

            var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A path leaves the folder.");

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            using var from = entry.Open();
            using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            left -= CopyAtMost(from, to, left);
        }
    }

    // Counts what comes out, because the zip's own sizes are only claims.
    private static long CopyAtMost(Stream from, Stream to, long most)
    {
        var buffer = new byte[128 * 1024];
        long copied = 0;
        int read;
        while ((read = from.Read(buffer)) > 0)
        {
            copied += read;
            if (copied > most) throw new InvalidDataException("The package unpacks to too much.");
            to.Write(buffer, 0, read);
        }

        return copied;
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,39}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Id();
}
