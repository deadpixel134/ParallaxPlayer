using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using StereoKit;

namespace ParallaxPlayer;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    struct DesktopRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool GetWorkArea(uint action, uint unused, out DesktopRect area, uint flags);

    static (int Width, int Height) InitialWindowSize()
    {
        const uint spiGetWorkArea = 0x0030;
        if (!GetWorkArea(spiGetWorkArea, 0, out var area, 0)) return (1280, 800);
        return ((area.Right - area.Left) * 9 / 10, (area.Bottom - area.Top) * 9 / 10);
    }

    sealed record Cue(double At,string Command,string Argument);
    static Cue[] ReadScript(string? path)
    {
        if(path==null)return [];
        return File.ReadLines(path).Select(l=>l.Trim()).Where(l=>l.Length>0&&!l.StartsWith('#'))
            .Select(l=>l.Split(' ',3,StringSplitOptions.RemoveEmptyEntries))
            .Select(c=>new Cue(double.Parse(c[0],CultureInfo.InvariantCulture),c[1],c.Length>2?c[2]:""))
            .OrderBy(c=>c.At).ToArray();
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            var result=Run(args,out var restart);
            if(result==0 && restart!=null)Process.Start(restart)?.Dispose();
            return result;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
    }
    static int Run(string[] args,out ProcessStartInfo? restart)
    {
        restart=null;
        CultureInfo.DefaultThreadCurrentCulture=CultureInfo.InvariantCulture;
        string? Arg(string name) {int i=Array.IndexOf(args,name); return i<0?null:i+1<args.Length?args[i+1]:throw new ArgumentException($"Missing value after {name}");}
        if(args.Contains("--help"))
        {
            Console.WriteLine("ParallaxPlayer [--file PATH] [--simulator [--companion] | --xr-only] [--script PATH] [--log PATH [--panel-log]] [--seconds N] [--loop] [--profile DIR] [--dump-dir DIR] [--fixture-markers] [--audio-dump WAV] [--quit-after-first] [--comfort-plugin PATH]");
            return 0;
        }
        string? logPath=Arg("--log");
        using var journal=new Journal(logPath);
        void LogEvent(string kind,object data)=>journal.Event(kind,data);
        bool sim=args.Contains("--simulator"),strict=args.Contains("--xr-only");
        if(sim&&strict)throw new ArgumentException("Choose one display mode");
        string profile=Arg("--profile")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ParallaxPlayer","Resume");
        bool showDesktop = !sim || args.Contains("--companion");
        bool primary=false;
        using var restore = showDesktop ? DesktopHost.RestoreSignal(profile,out primary) : null;
        if(restore != null && !primary && (args.Length==0 || args.Length==2 && args[0]=="--profile"))
        {
            restore.Set();
            return 0;
        }
        var windowSize = showDesktop ? (Width: 640, Height: 360) : InitialWindowSize();
        var settings=new SKSettings {
            appName="Parallax Player",assetsFolder=Path.Combine(AppContext.BaseDirectory,"Assets"),mode=sim?AppMode.Simulator:AppMode.XR,
            noFlatscreenFallback=false,origin=OriginMode.Local, renderMultisample=1,
            flatscreenWidth=windowSize.Width,flatscreenHeight=windowSize.Height,standbyMode=StandbyMode.None
        };
        if(showDesktop) System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        if(!SK.Initialize(settings)) { LogEvent("init-failed",new {sim,strict});return 2; }
        try
        {
            LogEvent("display",new {mode=SK.ActiveDisplayMode.ToString(),xr=Backend.XRType.ToString(),gpu=Backend.Graphics.ToString(),width=SK.System.displayWidth,height=SK.System.displayHeight,clockHz=Stopwatch.Frequency});
            if(strict && Backend.XRType!=BackendXRType.OpenXR) { LogEvent("xr-unavailable",new {reason="No OpenXR session; see runtime log"});return 2; }
            Renderer.EnableSky=false; Renderer.ClearColor=Color.Black;
            var estimator=ComfortPlugin.Load(Arg("--comfort-plugin"),LogEvent,trace:logPath!=null);
            using var session=new PlayerSession(profile,args.Contains("--loop"),LogEvent,estimator,markers:args.Contains("--fixture-markers"),audioDump:Arg("--audio-dump"),formatSeed:int.TryParse(Arg("--format-seed"),out var seed)?seed:null,
                formatTimeoutMs:int.TryParse(Arg("--format-timeout-ms"),out var timeoutMs) && timeoutMs>0?timeoutMs:8000);
            session.CanRetryVR=!sim && Backend.XRType!=BackendXRType.OpenXR;
            if(session.CanRetryVR)LogEvent("vr-fallback",new {hint="Connect this PC in Virtual Desktop or start Quest Link / Air Link, then press F5 to restart in VR."});
            if(showDesktop) DesktopHost.HideEngineWindow();
            using var desktop = showDesktop ? new DesktopHost(session, LogEvent, primary ? restore : null,profile) : null;
            string? file=Arg("--file")??(args.Length>0&&!args[0].StartsWith('-')?args[0]:null);
            var panel=new Panel(browseOnStart:file==null, session.Placements, profile);
            bool panelLog=logPath!=null && args.Contains("--panel-log");
            if(file!=null)session.Execute("open",file);
            var cues=ReadScript(Arg("--script"));
            string dumps=Arg("--dump-dir")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ParallaxPlayer","Diagnostics",Guid.NewGuid().ToString("N"));
            var runtime=Stopwatch.StartNew();
            double end=Arg("--seconds") is string s?double.Parse(s,CultureInfo.InvariantCulture):double.PositiveInfinity;
            int index=0; double next=0; long frames=0;
            bool centered=false,focused=false,diagnosticError=false;
            while(SK.Step(()=>
            {
                if(session.PreviousFrameCompleted() && args.Contains("--quit-after-first")){SK.Quit();return;}
                bool active=Backend.XRType!=BackendXRType.OpenXR || SK.AppFocus==AppFocus.Active;
                if (!centered && active) centered = session.Recenter();
                if(focused && !active){session.Execute("pause");session.SetPanelVisible(true, userAction: false);}
                focused=active;
                if(session.CanRetryVR && Input.Key(Key.F5).IsJustActive())session.Execute("restart-vr");
                double now=runtime.Elapsed.TotalSeconds;
                while(index<cues.Length && cues[index].At<=now)
                {
                    var cue=cues[index++];
                    if(cue.Command is "dump" or "unwrap" or "pair")
                    {
                        string[] fields=cue.Argument.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                        try
                        {
                            if(fields.Length is <1 or >3 || fields[0].Length>80 ||
                                !System.Text.RegularExpressions.Regex.IsMatch(fields[0],@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z"))
                                throw new ArgumentException("Capture name must be a simple filename using letters, digits, underscores or hyphens");
                            if(cue.Command=="pair")session.DumpPair(Path.Combine(dumps,fields[0]));
                            else session.Dump(Path.Combine(dumps,fields[0]),fields.Length>1?float.Parse(fields[1]):0,fields.Length>2?float.Parse(fields[2]):0,cue.Command=="unwrap");
                        }
                        catch(Exception e) when(e is ArgumentException or IOException or InvalidOperationException or FormatException)
                        { diagnosticError=true;LogEvent("capture-error",new{error=e.Message}); }
                    }
                    else if(cue.Command=="state")LogEvent("state",session.Metrics);
                    else if(cue.Command=="quit")SK.Quit();
                    else session.Execute(cue.Command,Environment.ExpandEnvironmentVariables(cue.Argument));
                }
                desktop?.ProcessCommands();
                if (centered && (desktop == null || Backend.XRType == BackendXRType.OpenXR)) panel.Draw(session);
                session.Draw(panel.ShadeVideo);
                desktop?.Step(now);
                frames++;
                if(logPath!=null&&now>=next){LogEvent("sample",new{sceneFrames=frames,metrics=session.Metrics,
                    activePanel=panel.ActivePage, libraryReady=!session.Library.Snapshot.Loading,
                    library=panelLog?panel.LibraryDiagnostics(session):null});next=now+.25;}
                if(now>=end)SK.Quit();
            })) { }
            LogEvent("exit",new {sceneFrames=frames,metrics=session.Metrics});
            if(session.RestartVRRequested)
            {
                restart=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
                if(Path.GetFileNameWithoutExtension(Environment.ProcessPath)!.Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                    restart.ArgumentList.Add(typeof(Program).Assembly.Location);
                if(session.CurrentFile.Length>0){restart.ArgumentList.Add("--file");restart.ArgumentList.Add(session.CurrentFile);}
                foreach(var name in new[]{"--profile","--comfort-plugin","--log","--seconds"})
                    if(Arg(name) is string value){restart.ArgumentList.Add(name);restart.ArgumentList.Add(value);}
                if(args.Contains("--loop"))restart.ArgumentList.Add("--loop");
                LogEvent("vr-restart",new {file=session.CurrentFile});
            }
            return diagnosticError?3:0;
        }
        catch(Exception e){LogEvent("failure",new{error=e.ToString()});return 1;}
        finally{SK.Shutdown();}
    }
}
