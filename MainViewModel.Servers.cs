using System.Diagnostics;
using System.Windows.Input;
using KpcLauncher.Core;

namespace KpcLauncher;

// The team's switch between the normal and the test server. The server decides who sees it (a permanent tester code,
// GET /auth/player/access), and the test server refuses everybody else by itself.
public sealed partial class MainViewModel
{
    private bool _isTeam;
    /// <summary>Starts the replacing launcher; the checks put their own here.</summary>
    internal Func<ProcessStartInfo,bool> StartLauncher {get;set;}=info=>{using var started=Process.Start(info);return started is not null;};
    public bool IsTestServer=>LauncherEnvironment.IsTestServer;
    /// <summary>On TEST the switch always shows: a revoked code or a stopped test server must not lock anyone in.</summary>
    public bool CanChooseServer=>IsTestServer||_isTeam;
    public string ServerLabel=>IsTestServer?"Server: TEST":"Server: Normal";
    public string SwitchServerText=>IsTestServer?"Switch to normal server":"Switch to test server";
    public ICommand SwitchServerCommand {get;private set;}=null!;
    // Play stays busy until the game has closed, so a running game blocks the switch.
    private void InitializeServerCommands()=>SwitchServerCommand=new RelayCommand(SwitchServer,()=>!IsBusy&&CanChooseServer);
    internal void SetTeam(bool value)=>_ui.Post(()=>
    {
        if(_isTeam==value)return;
        _isTeam=value;OnPropertyChanged(nameof(CanChooseServer));Requery();
    });
    private async Task RefreshTeamAsync(CancellationToken ct)
    {
        if(IsTestServer)return;
        if(!HasTesterAccess){SetTeam(false);return;}
        try {SetTeam((await _testers.PlayerAccessAsync(ct).ConfigureAwait(false)).IsTeam);}
        catch(Exception ex) when(!ct.IsCancellationRequested)
        {
            // Only the switch depends on this answer: normal play goes on without it.
            SetTeam(false);
            CrashLog.WriteException("server switch check",ex);
        }
    }
    private void SwitchServer()
    {
        if(IsBusy||!CanChooseServer)return;
        TrySaveConfig();
        try
        {
            LauncherEnvironment.StartOn(!IsTestServer,StartLauncher);
        }
        catch(Exception ex)
        {
            CrashLog.WriteException("server switch",ex);
            Log_("Could not switch the server: "+ex.Message,LogLevel.Error);
            // The clicked switch shows the server still in use again.
            OnPropertyChanged(nameof(IsTestServer));
            return;
        }
        DesktopUi.Exit();
    }
}
