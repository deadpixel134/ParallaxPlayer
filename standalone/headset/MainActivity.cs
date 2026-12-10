using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Net.Wifi;
using Android.Runtime;
using StereoKit;

namespace ParallaxPlayer;

[Activity(Name="dev.parallax.player.PlayerActivity", MainLauncher=true, Exported=true,
    LaunchMode=LaunchMode.SingleTask, ScreenOrientation=ScreenOrientation.Landscape,
    ConfigurationChanges=ConfigChanges.ScreenSize|ConfigChanges.Orientation|ConfigChanges.KeyboardHidden,
    Theme="@android:style/Theme.Material.NoActionBar.Fullscreen")]
[IntentFilter([Intent.ActionMain],Categories=[Intent.CategoryLauncher,"org.khronos.openxr.intent.category.IMMERSIVE_HMD","com.oculus.intent.category.VR"])]
public sealed class MainActivity : Activity
{
    static readonly object sessionGate = new();
    Thread? render;
    volatile bool stopping, suspend, xrRunning;
    WifiManager.MulticastLock? multicast;
    internal static MainActivity Current {get;private set;}=null!;
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        if(CheckSelfPermission(Android.Manifest.Permission.ReadExternalStorage)!=Permission.Granted)
            RequestPermissions(OperatingSystem.IsAndroidVersionAtLeast(30)
                ? [Android.Manifest.Permission.ReadExternalStorage]
                : [Android.Manifest.Permission.ReadExternalStorage,Android.Manifest.Permission.WriteExternalStorage],1);
        else StartPlayer();
    }
    public override void OnRequestPermissionsResult(int code,string[] permissions,Permission[] results)
    {
        base.OnRequestPermissionsResult(code,permissions,results);
        if(code==1) StartPlayer();
    }
    void StartPlayer()
    {
        if(render!=null)return;
        var wifi=(WifiManager?)ApplicationContext?.GetSystemService(WifiService);
        multicast=wifi?.CreateMulticastLock("Parallax discovery");multicast?.Acquire();
        string profile=Path.Combine(FilesDir!.AbsolutePath,"headset");
        Directory.CreateDirectory(profile);
        render=new Thread(()=>{
            lock(sessionGate){
                if(stopping){multicast?.Release();return;}
                Run(profile);
            }
        }){Name="Parallax XR"};
        render.Start();
    }
    void Run(string profile)
    {
        bool initialized=false;
        try {
            Current=this;
            SK.AndroidActivity=this;
            HeadsetSources.Initialize(profile);
            HeadsetProfile.Initialize(this,profile);
            Java.Lang.JavaSystem.LoadLibrary("mpv");
            Java.Lang.JavaSystem.LoadLibrary("headset");
            initialized=SK.Initialize(new SKSettings {appName="Parallax Player",assetsFolder="",mode=AppMode.XR,
                noFlatscreenFallback=true, origin=OriginMode.Local, renderMultisample=1,standbyMode=StandbyMode.Slow});
            if(!initialized)throw new InvalidOperationException("OpenXR 초기화 실패");
            xrRunning=true;
            Renderer.EnableSky=false;Renderer.ClearColor=Color.Black;
            using var player=new PlayerSession(profile,false,(_,_)=>{},CreateComfort());
            var panel=new Panel(true,player.Placements,profile);
            UI.PushTextStyle(TextStyle.FromFont(Font.FromFile(PlayerFonts.Regular)??Default.Font,.015f,Color.White));
            bool centered=false,focused=false;
            while(!stopping && SK.Step(()=>{
                bool active=SK.AppFocus==AppFocus.Active;
                if(active && !centered) centered=player.Recenter();
                if((focused&&!active)||suspend){suspend=false;player.Execute("pause");player.SetPanelVisible(true,false);}
                focused=active;player.PreviousFrameCompleted();
                if(centered && !HeadsetSources.Draw()) panel.Draw(player);
                player.Draw(panel.ShadeVideo);
            })) {}
            UI.PopTextStyle();
        } catch(Exception ex) {
            Android.Util.Log.Error("Parallax",ex.ToString());
            RunOnUiThread(()=>{if(!IsFinishing && !IsDestroyed)new AlertDialog.Builder(this)!.SetMessage(ex.Message)!.SetPositiveButton("닫기",(_,_)=>Finish())!.Show();});
            return;
        } finally {
            xrRunning=false;
            if(initialized)SK.Shutdown();
            HeadsetSources.Stop();multicast?.Release();
        }
        if(!stopping)RunOnUiThread(Finish);
    }
    static IPlayerComfort? CreateComfort()
    {
        try { return new NativeComfort(null); }
        catch(System.Runtime.InteropServices.COMException ex) {
            Android.Util.Log.Warn("Parallax","GPU 시차 보정을 초기화하지 못했습니다. "+ex.Message);
            return null;
        }
    }
    protected override void OnPause(){suspend=true;base.OnPause();}
    protected override void OnDestroy(){stopping=true;if(xrRunning)SK.Quit();base.OnDestroy();}
}
internal static class PlayerFonts
{
    internal const string Regular="Pretendard-Regular.ttf", Bold="Pretendard-Bold.ttf";
}
