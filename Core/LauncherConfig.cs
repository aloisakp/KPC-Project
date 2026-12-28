using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KpcLauncher.Core;

public sealed record ArchiveSpec(string Label, ulong ManifestId);

public sealed class LauncherConfig
{
    public const uint AppId = 844870;
    public const uint DepotId = 844871;

    public static IReadOnlyList<ArchiveSpec> RequiredArchives { get; } =
    [
        new("Archive A", 4819182874103212568UL),
        new("Archive B", 6221929141711975568UL),
    ];

    public string StorageRoot { get; set; } = "";
    public string SteamRoot { get; set; } = "";

    // An explicit owned override remains available to automated development tests;
    // the installed launcher uses the same settings/session directory as 0.5.3.
    internal static bool HasDevelopmentRoot => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RelayDevelopment.RootVariable));
    public static string AppDataDir => LauncherEnvironment.IsTestServer ? LauncherEnvironment.TestAppDataDir : NormalAppDataDir;
    internal static string NormalAppDataDir => HasDevelopmentRoot
        ? Path.Combine(RelayDevelopment.StateRoot,RelayDevelopment.SplitServer ? "split-launcher" : "launcher")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KPCLauncher");

    private static string ConfigPath => Path.Combine(AppDataDir, "preservation-settings.json");

    public string ArchiveDirectory(ArchiveSpec archive) =>
        Path.Combine(StorageRoot, archive.ManifestId.ToString());

    public static LauncherConfig Load()
    {
        RetireLegacyEndpoints(Path.Combine(AppDataDir, "config.json"));
        LauncherConfig config;
        try
        {
            var source = File.Exists(ConfigPath) ? ConfigPath : Path.Combine(AppDataDir, "config.json");
            config = File.Exists(source)
                ? JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(source)) ?? new LauncherConfig()
                : new LauncherConfig();
        }
        catch
        {
            config = new LauncherConfig();
        }
        if (LauncherEnvironment.IsTestServer)
            config = WithNormalDownloads(config, Path.Combine(NormalAppDataDir, "preservation-settings.json"), DefaultStorageRoot());

        if (string.IsNullOrWhiteSpace(config.StorageRoot))
            config.StorageRoot = DefaultStorageRoot();

        return config;
    }

    /// <summary>Both servers play the same preserved game files (about 55 GB), and the private runtime locks their folder
    /// for each merge or play. So a TEST profile that is new, or still has the untouched default folder with nothing
    /// in it, uses the normal profile's folder. A folder somebody chose for TEST, or one with downloads, is kept.</summary>
    internal static LauncherConfig WithNormalDownloads(LauncherConfig test, string normalSettings, string testDefault)
    {
        try
        {
            var fresh = string.IsNullOrWhiteSpace(test.StorageRoot);
            if (!fresh && (!SafePaths.Same(test.StorageRoot, testDefault) || PreservationPipeline.CompletedCount(test) > 0)) return test;
            if (!File.Exists(normalSettings) ||
                JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(normalSettings)) is not { } normal ||
                string.IsNullOrWhiteSpace(normal.StorageRoot)) return test;
            if (fresh || PreservationPipeline.CompletedCount(normal) > 0)
                test.StorageRoot = normal.StorageRoot;
            if (fresh && string.IsNullOrWhiteSpace(test.SteamRoot)) test.SteamRoot = normal.SteamRoot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { }
        return test;
    }

    internal static void RetireLegacyEndpoints(string path)
    {
        if (!File.Exists(path)) return;
        SafePaths.NoLinks(path);
        if (new FileInfo(path).Length > 1024 * 1024)
            throw new IOException("Legacy launcher settings are too large to migrate safely.");
        if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject settings) return;
        var removed = false;
        foreach (var key in settings.Select(p => p.Key).ToArray())
            if (key.Equals("ServerHost", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("AccountServerBaseUrl", StringComparison.OrdinalIgnoreCase))
                removed |= settings.Remove(key);
        if (!removed) return;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>
    /// Prefers the drive Steam is on. Steam always stages a depot download inside its own
    /// library, so a storage root on the same volume turns filing an archive into a rename
    /// instead of a 30 GB copy.
    /// </summary>
    private static string DefaultStorageRoot()
    {
        if(HasDevelopmentRoot)return Path.Combine(RelayDevelopment.StateRoot,LauncherEnvironment.IsTestServer ? "test-downloads" :
            RelayDevelopment.SplitServer ? "split-storage" : "downloads");
        var folder=LauncherEnvironment.IsTestServer ? "KPC Test Preservation" : "KPC Preservation";
        // Native Steam commonly maps to Wine's Z: (/); do not write at the Linux filesystem root.
        if(SteamInstall.Find() is {IsNativeLinux:false,Root:{Length:>0} steamRoot} && Path.GetPathRoot(steamRoot) is {Length:>0} drive)
            return Path.Combine(drive,folder);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),folder);
    }

    public void Save()
    {
        Directory.CreateDirectory(AppDataDir);
        var text = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        // The server switch saves, starts the other launcher and closes. The save on closing must not rewrite the file
        // while that launcher reads it, so unchanged settings are left alone.
        if (File.Exists(ConfigPath) && File.ReadAllText(ConfigPath) == text) return;
        File.WriteAllText(ConfigPath, text);
    }
}
