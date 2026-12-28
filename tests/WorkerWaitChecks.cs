using System.Diagnostics;
using KpcLauncher.Core;

/// <summary>
/// TesterPackageHost.WaitForWorkerAsync with stand-in workers (20 Oct 2026): a process the session started kept the
/// worker's output pipe open after the worker ended, and the launcher waited on it with "launching" forever. A Cancel
/// first lets a play worker end its own session and ends it only after the grace.
/// </summary>
static class WorkerWaitChecks
{
    private static readonly string Cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

    private static Process Worker(string script)
    {
        var start = new ProcessStartInfo(Cmd) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("/d");start.ArgumentList.Add("/c");start.ArgumentList.Add(script);
        return Process.Start(start)!;
    }

    private static async Task<(TimeSpan Elapsed, Exception? Error)> Wait(Process worker, bool graceful, int cancelAfterMs = -1)
    {
        using var cancel = new CancellationTokenSource();
        if (cancelAfterMs >= 0) cancel.CancelAfter(cancelAfterMs);
        var clock = Stopwatch.StartNew();
        try
        {
            await TesterPackageHost.WaitForWorkerAsync(worker, worker.StandardOutput.ReadToEndAsync(),
                worker.StandardError.ReadToEndAsync(), graceful, cancel.Token).WaitAsync(TimeSpan.FromSeconds(40));
            return (clock.Elapsed, null);
        }
        catch (Exception error) { return (clock.Elapsed, error); }
    }

    public static async Task Run(Action<bool, string> check)
    {
        // The pipe-holding child is a 30-second ping that ends by itself: nothing here searches for or ends other processes.
        {
            // The worker exits at once; the child it left (start /b) holds its output pipe for half a minute.
            {
                using var worker = Worker("start /b PING.EXE -n 30 127.0.0.1 & echo done & exit 0");
                var (elapsed, error) = await Wait(worker, graceful: false);
                check(error is null && elapsed < TimeSpan.FromSeconds(6) && worker.ExitCode == 0,
                    $"an ended worker is reported although its child holds its output pipe ({elapsed}, {error?.GetType().Name})");
            }
            // Cancel, play: a worker that ends its own session within the grace exits by itself and is not ended.
            {
                using var worker = Worker("PING.EXE -n 3 127.0.0.1 >nul & exit 0");
                var (elapsed, error) = await Wait(worker, graceful: true, cancelAfterMs: 100);
                check(error is OperationCanceledException && worker.HasExited && worker.ExitCode == 0 && elapsed < TimeSpan.FromSeconds(6),
                    $"a cancelled play worker gets its grace and ends by itself ({elapsed}, exit {(worker.HasExited ? worker.ExitCode : -1)})");
            }
            // Cancel, play: a worker that ignores Cancel is ended after the grace.
            {
                using var worker = Worker("PING.EXE -n 60 127.0.0.1 >nul & exit 0");
                var (elapsed, error) = await Wait(worker, graceful: true, cancelAfterMs: 100);
                var bound = TesterPackageHost.WorkerCancelGrace + TesterPackageHost.OutputGrace * 2 + TimeSpan.FromSeconds(2);
                check(error is OperationCanceledException && worker.HasExited && worker.ExitCode != 0 &&
                    elapsed >= TesterPackageHost.WorkerCancelGrace && elapsed < bound,
                    $"a cancelled play worker that does not stop is ended after the grace ({elapsed})");
            }
            // Cancel, other operations: the worker is ended at once.
            {
                using var worker = Worker("PING.EXE -n 60 127.0.0.1 >nul & exit 0");
                var (elapsed, error) = await Wait(worker, graceful: false, cancelAfterMs: 100);
                check(error is OperationCanceledException && worker.HasExited && elapsed < TimeSpan.FromSeconds(5),
                    $"a cancelled worker without a grace is ended at once ({elapsed})");
            }
        }
    }
}
