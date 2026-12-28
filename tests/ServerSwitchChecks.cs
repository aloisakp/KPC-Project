using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KpcLauncher;
using KpcLauncher.Core;

/// <summary>The team's Normal/Test switch. Runs inside the checks' owned state root, never in a real profile.</summary>
internal static class ServerSwitchChecks
{
    private const string Steam="76561198000000001";
    private sealed class Handler(HttpStatusCode status,string body):HttpMessageHandler
    {
        public string Seen="";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Seen=request.Method+" "+request.RequestUri+" "+request.Headers.Authorization;
            return Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(body,Encoding.UTF8,"application/json")});
        }
    }
    private sealed class Silent:HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {await Task.Delay(Timeout.Infinite,ct);throw new InvalidOperationException();}
    }
    private static async Task<(bool Team,string Seen)> Ask(string body)
    {
        var handler=new Handler(HttpStatusCode.OK,body);
        using var client=new TesterClient(new HttpClient(handler),new TesterSession(Steam,new string('a',43),LauncherEnvironment.LiveServer));
        return ((await client.PlayerAccessAsync(default)).IsTeam,handler.Seen);
    }
    public static async Task Run(Action<bool,string> check,string root)
    {
        // Who sees the switch.
        var permanent=await Ask("""{"schema":"kp-player-access/v2","playtest":true,"tier":"team","revision":"x","features":{"channel3":true},"others":true,"karmaKit":true}""");
        check(permanent.Team,"a permanent tester code shows the server switch");
        check(permanent.Seen=="GET https://178.104.156.210:11109/auth/player/access Bearer "+new string('a',43),
            "the normal server is asked with the launcher's own sign-in");
        check(!(await Ask("""{"schema":"kp-player-access/v2","playtest":true,"tier":"playtest","others":false}""")).Team,"a temporary code never sees the switch");
        check(!(await Ask("""{"schema":"kp-player-access/v2","playtest":false,"tier":"team"}""")).Team,"\"team\" for everybody (playtest off) does not show the switch");
        foreach(var body in new[]{"{}","""{"tier":"team","playtest":true}""","""{"schema":"other/v1","tier":"team","playtest":true}"""})
            check(!(await Ask(body)).Team,"an answer without the known access record does not show the switch");

        // Anything but a clear yes hides the switch and leaves the sign-in alone.
        foreach(var status in new[]{HttpStatusCode.Unauthorized,HttpStatusCode.Forbidden,HttpStatusCode.ServiceUnavailable})
        {
            using var client=new TesterClient(new HttpClient(new Handler(status,"{}")),new TesterSession(Steam,new string('a',43),LauncherEnvironment.LiveServer));
            var refused=false;try{await client.PlayerAccessAsync(default);}catch(TesterException){refused=true;}
            check(refused && client.Session is not null,$"{(int)status} for the switch question never signs the player out");
        }
        var patience=TesterClient.AccessTimeout;TesterClient.AccessTimeout=TimeSpan.FromMilliseconds(100);
        try
        {
            using var client=new TesterClient(new HttpClient(new Silent()),new TesterSession(Steam,new string('a',43),LauncherEnvironment.LiveServer));
            var ended=false;try{await client.PlayerAccessAsync(default).WaitAsync(TimeSpan.FromSeconds(10));}catch(OperationCanceledException){ended=true;}
            check(ended,"a silent server does not hold up the launcher");
        }
        finally{TesterClient.AccessTimeout=patience;}

        var original=LauncherEnvironment.IsTestServer;
        check(LauncherConfig.HasDevelopmentRoot && LauncherEnvironment.ChoiceFile.StartsWith(root,StringComparison.OrdinalIgnoreCase),
            "these checks keep the remembered choice in their own folder");
        check(LauncherEnvironment.TestAppDataDir.StartsWith(root,StringComparison.OrdinalIgnoreCase),"these checks never touch the real test profile");
        try
        {
            // The remembered choice.
            LauncherEnvironment.SelectAtStart([]);
            check(!LauncherEnvironment.IsTestServer,"without a choice the launcher starts on the normal server");
            ProcessStartInfo? started=null;
            LauncherEnvironment.StartOn(true,info=>{started=info;return true;});
            check(started!.FileName==Environment.ProcessPath && started.ArgumentList.SequenceEqual(["--test-server"]) && !started.UseShellExecute,
                "switching to test starts this same launcher on the test server");
            LauncherEnvironment.SelectAtStart([]);
            check(LauncherEnvironment.IsTestServer && TesterClient.Server==LauncherEnvironment.TestServer,"the test choice is kept for the next normal start");
            var file=LauncherEnvironment.ChoiceFile;
            check(!file.StartsWith(LauncherEnvironment.TestAppDataDir,StringComparison.OrdinalIgnoreCase),"both servers read the choice from the normal profile");
            LauncherEnvironment.StartOn(false,info=>{started=info;return true;});
            check(started.ArgumentList.Count==0 && !File.Exists(file),"switching back starts without the test switch and forgets the choice");
            LauncherEnvironment.SelectAtStart([]);
            check(!LauncherEnvironment.IsTestServer,"after switching back the launcher starts on the normal server");
            LauncherEnvironment.SelectAtStart(["--test-server"]);
            check(LauncherEnvironment.IsTestServer && !File.Exists(file),"--test-server still works and does not change the choice");
            foreach(var fail in new Func<ProcessStartInfo,bool>[]{_=>false,_=>throw new System.ComponentModel.Win32Exception("blocked")})
            {
                var refused=false;
                try{LauncherEnvironment.StartOn(true,fail);}catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){refused=true;}
                check(refused && !LauncherEnvironment.RemembersTest(),"a launcher that cannot restart keeps the previous server");
                LauncherEnvironment.Remember(true);
                try{LauncherEnvironment.StartOn(false,fail);}catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
                check(LauncherEnvironment.RemembersTest(),"a failed switch back keeps the test server");
                LauncherEnvironment.Remember(false);
            }
            foreach(var content in new[]{"https://foreign.invalid","tests","",new string(' ',40)+"test"})
            {
                File.WriteAllText(file,content);LauncherEnvironment.SelectAtStart([]);
                check(!LauncherEnvironment.IsTestServer,"a damaged choice file means the normal server");
            }
            File.Delete(file);
            // Somebody whose first start ever was --test-server has no normal profile yet.
            var normalProfile=LauncherConfig.NormalAppDataDir;var aside=normalProfile+".aside";
            if(Directory.Exists(normalProfile))Directory.Move(normalProfile,aside);
            try{var began=false;LauncherEnvironment.StartOn(false,_=>began=true);check(began,"switching to normal works before a normal profile exists");}
            finally{if(Directory.Exists(aside))Directory.Move(aside,normalProfile);}
            // The real path through Load.
            LauncherEnvironment.Select([]);
            var before=LauncherConfig.Load();before.Save();
            var written=File.GetLastWriteTimeUtc(Path.Combine(normalProfile,"preservation-settings.json"));
            await Task.Delay(30);LauncherConfig.Load().Save();
            check(File.GetLastWriteTimeUtc(Path.Combine(normalProfile,"preservation-settings.json"))==written,"unchanged settings are not rewritten while the other launcher reads them");
            LauncherEnvironment.Select(["--test-server"]);
            check(LauncherConfig.Load().StorageRoot==before.StorageRoot,"a new test profile starts with the normal profile's folder");
        }
        finally {LauncherEnvironment.Select(original?["--test-server"]:[]);}
        Window(check,null);

        // The preserved downloads are shared; a TEST profile's own downloads are kept.
        var folder=Path.Combine(root,"switch");Directory.CreateDirectory(folder);
        var settings=Path.Combine(folder,"normal.json");
        LauncherConfig At(string name,bool downloaded)
        {
            var value=new LauncherConfig{StorageRoot=Path.Combine(folder,name)};
            if(downloaded)foreach(var archive in LauncherConfig.RequiredArchives)Stamp(value,archive);
            return value;
        }
        var normal=At("normal",true);normal.SteamRoot="steam-here";
        File.WriteAllText(settings,JsonSerializer.Serialize(normal));
        check(PreservationPipeline.CompletedCount(normal)==LauncherConfig.RequiredArchives.Count,"fixture: the normal profile has its downloads");
        var fresh=LauncherConfig.WithNormalDownloads(new LauncherConfig(),settings,Path.Combine(folder,"empty"));
        check(fresh.StorageRoot==normal.StorageRoot && fresh.SteamRoot=="steam-here","a first start on test uses the existing downloads");
        check(LauncherConfig.WithNormalDownloads(At("empty",false),settings,Path.Combine(folder,"empty")).StorageRoot==normal.StorageRoot,"an old test profile without downloads uses the existing ones");
        var own=At("own",true);
        check(LauncherConfig.WithNormalDownloads(At("chosen",false),settings,Path.Combine(folder,"empty")).StorageRoot==Path.Combine(folder,"chosen"),"an empty folder somebody chose for test is kept");
        check(LauncherConfig.WithNormalDownloads(own,settings,Path.Combine(folder,"empty")).StorageRoot==Path.Combine(folder,"own"),"a test profile with its own downloads keeps them");
        check(LauncherConfig.WithNormalDownloads(new LauncherConfig(),Path.Combine(folder,"missing.json"),"").StorageRoot=="","no normal profile changes nothing");
        File.WriteAllText(settings,"{broken");
        check(LauncherConfig.WithNormalDownloads(new LauncherConfig(),settings,Path.Combine(folder,"empty")).StorageRoot=="","damaged normal settings change nothing");
    }
    private static void Stamp(LauncherConfig config,ArchiveSpec archive)
    {
        var directory=config.ArchiveDirectory(archive);Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,".kpdl-complete"),archive.ManifestId.ToString());
    }
    /// <summary>The real window (never shown, no network): who sees the switch, and what clicking it does. With an output
    /// folder it also draws the three cases.</summary>
    public static void Window(Action<bool,string> check,string? output)
    {
        check(LauncherConfig.HasDevelopmentRoot,"the window checks run on their own state folder");
        Exception? failure=null;
        var oldExit=DesktopUi.Exit;
        var thread=new Thread(()=>
        {
            try
            {
                var app=new App();app.InitializeComponent();
                foreach(var (name,test,team) in new[]{("playtester",false,false),("team-normal",false,true),("team-test",true,false)})
                {
                    // The window is built on the owned root, so no real TEST profile is read or written.
                    LauncherEnvironment.Select([]);
                    var window=new MainWindow();var model=(MainViewModel)window.DataContext;
                    LauncherEnvironment.Select(test?["--test-server"]:[]);
                    var content=(FrameworkElement)window.Content;
                    model.SetTeam(team);
                    foreach(var property in new[]{nameof(model.IsTestServer),nameof(model.CanChooseServer)})
                        typeof(MainViewModel).GetMethod("OnPropertyChanged",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(model,[property]);
                    void Settle()
                    {
                        app.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        content.Measure(new Size(960,640));content.Arrange(new Rect(0,0,960,640));content.UpdateLayout();
                    }
                    Settle();
                    var box=Find<CheckBox>(content).Single(b=>ReferenceEquals(b.Command,model.SwitchServerCommand));
                    var shown=((FrameworkElement)box.Parent).Visibility==Visibility.Visible;
                    check(shown==(test||team),name+": the switch is "+(test||team?"shown":"hidden"));
                    check(model.IsHome,name+": the window opens on Home");
                    if(output is not null)Draw(content,Path.Combine(output,"server-switch-"+name+".png"));
                    if(!shown)
                    {
                        // The whole question: signed in with access, the server's answer decides.
                        void Answer(HttpStatusCode status,string tier,bool expected,string what)
                        {
                            var client=new TesterClient(new HttpClient(new Handler(status,"{\"schema\":\"kp-player-access/v2\",\"playtest\":true,\"tier\":\""+tier+"\"}")),
                                new TesterSession(Steam,new string('a',43),LauncherEnvironment.LiveServer));
                            const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
                            typeof(MainViewModel).GetField("_testers",hidden)!.SetValue(model,client);
                            typeof(MainViewModel).GetField("_hasTesterAccess",hidden)!.SetValue(model,true);
                            ((Task)typeof(MainViewModel).GetMethod("RefreshTeamAsync",hidden)!.Invoke(model,[CancellationToken.None])!).GetAwaiter().GetResult();
                            check(model.CanChooseServer==expected && client.Session is not null,what);
                        }
                        Answer(HttpStatusCode.OK,"team",true,"a permanent code makes the switch appear");
                        Answer(HttpStatusCode.Unauthorized,"team",false,"a refused question hides it and keeps the sign-in");
                        Answer(HttpStatusCode.OK,"team",true,"it appears again");
                        Answer(HttpStatusCode.OK,"playtest",false,"a temporary code hides it");
                        model.StartLauncher=_=>throw new Exception("started without a permanent code");
                        model.SwitchServerCommand.Execute(null);
                        check(!LauncherEnvironment.RemembersTest(),name+": the switch command does nothing");
                        continue;
                    }
                    check(box.IsEnabled && box.IsChecked==test,name+": the switch shows the server in use");
                    var exits=0;var starts=new List<bool>();DesktopUi.Exit=()=>exits++;
                    // The same path as a mouse or keyboard click: OnClick toggles the box, then runs its command.
                    void Click(){typeof(CheckBox).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(box,null);Settle();}
                    model.StartLauncher=info=>{starts.Add(info.ArgumentList.Contains("--test-server"));return false;};
                    Click();
                    check(starts.SequenceEqual([!test]) && exits==0 && box.IsChecked==test,name+": a failed restart keeps the window, and the switch shows the same server");
                    model.StartLauncher=info=>{starts.Add(info.ArgumentList.Contains("--test-server"));return true;};
                    Click();
                    check(starts.Count==2 && starts[1]==!test && exits==1 && LauncherEnvironment.RemembersTest()==!test,name+": one click starts the other server and closes this window once");
                    LauncherEnvironment.Remember(false);
                    typeof(MainViewModel).GetProperty("IsBusy")!.SetValue(model,true);
                    model.SwitchServerCommand.Execute(null);
                    check(!model.SwitchServerCommand.CanExecute(null) && starts.Count==2,name+": no switching while the launcher works or the game runs");
                    typeof(MainViewModel).GetProperty("IsBusy")!.SetValue(model,false);
                }
            }
            catch(Exception ex){failure=ex;}
            finally{LauncherEnvironment.Select([]);DesktopUi.Exit=oldExit;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(failure is not null)throw new Exception("FAIL: server switch window: "+failure.Message,failure);
    }
    private static IEnumerable<T> Find<T>(DependencyObject parent) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T found)yield return found;
            foreach(var inner in Find<T>(child))yield return inner;
        }
    }
    private static void Draw(FrameworkElement content,string file)
    {
        var bitmap=new RenderTargetBitmap(1920,1280,192,192,PixelFormats.Pbgra32);bitmap.Render(content);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var stream=File.Create(file);encoder.Save(stream);
    }
    public static void Preview(Action<bool,string> check,string root,string output)
    {
        File.WriteAllText(Path.Combine(root,RelayDevelopment.MarkerName),JsonSerializer.Serialize(new{
            schema="kp-relay-sandbox/v1",baseline=RelayDevelopment.Baseline,root=Path.GetFullPath(root)}));
        Environment.SetEnvironmentVariable(RelayDevelopment.RootVariable,root);
        Window(check,output);
        Console.WriteLine("Server switch pictures: "+output);
    }
}
