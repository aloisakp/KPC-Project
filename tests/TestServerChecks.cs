using KpcLauncher.Core;

internal static class TestServerChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var original = LauncherEnvironment.IsTestServer;
        var liveState = LauncherConfig.AppDataDir;
        var session = new TesterSession("76561198000000001", new string('a',43), LauncherEnvironment.LiveServer);
        try
        {
            LauncherEnvironment.Select(["--test-server"]);
            check(TesterClient.Server == "https://178.104.156.210:11209", "test switch selects only the fixed pinned test endpoint");
            check(LauncherConfig.AppDataDir == LauncherEnvironment.TestAppDataDir && LauncherConfig.AppDataDir != liveState,
                "test settings, Steam authorization, package cache and logs use a separate profile");
            check(!TesterClient.ValidSession(session) && !TesterClient.ValidSession(TesterClient.MigrateSession(session with {Server="https://178.104.156.210:11006"})!),
                "test mode refuses live and legacy live sessions");
            check(TesterClient.ValidSession(session with {Server=LauncherEnvironment.TestServer}), "test mode accepts its own endpoint-bound session");
            check(await new LauncherUpdater().CheckAsync() is null, "a separate test build is not installed, so it never applies a launcher update");
            foreach(var flag in new[]{"--test-server=https://foreign.invalid", "--test-server=0", "--test-server-url"})
            {
                var refused=false;
                try {LauncherEnvironment.Select([flag]);} catch(InvalidOperationException){refused=true;}
                check(refused, "test selector refuses endpoint overrides and malformed values");
            }
            LauncherEnvironment.Select([]);
            check(LauncherConfig.AppDataDir == liveState, "ordinary launch returns to its original settings directory");
            check(!TesterClient.ValidSession(session with {Server=LauncherEnvironment.TestServer}), "live mode refuses test sessions");
        }
        finally {LauncherEnvironment.Select(original ? ["--test-server"] : []);}
    }
}
