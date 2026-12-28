using System.Diagnostics;
using System.IO;

namespace KpcLauncher.Core;

/// <summary>The command line, or the team's server switch, selects one of two fixed environments, never an arbitrary
/// server address. Choosing TEST grants nothing: that server admits permanent tester codes only.</summary>
public static class LauncherEnvironment
{
    public const string LiveServer = "https://178.104.156.210:11109";
    public const string TestServer = "https://178.104.156.210:11209";
    public static bool IsTestServer { get; private set; }
    /// <summary>With an owned development root (the checks) TEST stays inside it too, never in a real profile.</summary>
    public static string TestAppDataDir => LauncherConfig.HasDevelopmentRoot ? Path.Combine(RelayDevelopment.StateRoot, "test-launcher") : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KPCLauncher-Test");
    /// <summary>Remembers the switch in the normal profile. Only the exact word "test" selects TEST.</summary>
    internal static string ChoiceFile => Path.Combine(LauncherConfig.NormalAppDataDir, "server-choice.txt");
    /// <summary>The window's start: the switch, or a remembered TEST choice.</summary>
    public static void SelectAtStart(string[] args)
    {
        Select(args);
        if (!IsTestServer) IsTestServer = RemembersTest();
    }
    internal static bool RemembersTest()
    {
        try { return new FileInfo(ChoiceFile) is { Exists: true, Length: <= 16 } && File.ReadAllText(ChoiceFile).Trim() == "test"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    internal static void Remember(bool test)
    {
        if (!test) { if (File.Exists(ChoiceFile)) File.Delete(ChoiceFile); return; }
        Directory.CreateDirectory(LauncherConfig.NormalAppDataDir);
        File.WriteAllText(ChoiceFile, "test");
    }
    /// <summary>Remembers the other server and starts a second launcher on it; the caller then closes this one. Each
    /// server keeps its own profile (sign-in, settings, log), so the process is replaced rather than changed. When it
    /// cannot start, the previous choice is put back.</summary>
    internal static void StartOn(bool test, Func<ProcessStartInfo, bool> start)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath ??
            throw new InvalidOperationException("The launcher could not find its own program file.")) { UseShellExecute = false };
        if (test) info.ArgumentList.Add("--test-server");
        var previous = RemembersTest();
        Remember(test);
        try { if (!start(info)) throw new InvalidOperationException("The launcher could not restart."); }
        catch { Remember(previous); throw; }
    }
    public static void Select(string[] args)
    {
        if (args.Any(arg => arg.StartsWith("--test-server", StringComparison.Ordinal) && arg != "--test-server"))
            throw new InvalidOperationException("Use --test-server without an address or value.");
        IsTestServer = args.Contains("--test-server", StringComparer.Ordinal);
    }
}
