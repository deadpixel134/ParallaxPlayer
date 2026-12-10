using System.Net;
using StereoKit;
namespace ParallaxPlayer;
internal static class HeadsetSources {
    static string root="";
    static NetworkCatalog catalog=null!;
    static readonly object gate=new();
    static readonly Dictionary<string,ShareLogin> logins=[];
    static int session;
    static NetworkStreamServer? server;
    static Action<string>? openFolder;
    static Pose pose;
    static string address="smb://",user="",password="",status="";
    static Task<List<SourceItem>>? discovery;
    static Task<string>? connecting;
    static List<SourceItem> found=[];
    internal static string Movies=>Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryMovies)!.AbsolutePath;
    internal static string CanonicalPath(string path){using var file=new Java.IO.File(path);return file.CanonicalPath;}
    internal static string Storage=>Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath;
    internal static bool Video(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".mp4" or ".m4v" or ".mkv" or ".avi" or ".mov" or ".webm" or ".ts" or ".m2ts" or ".mpeg" or ".mpg" or ".wmv" or ".vob" or ".flv" or ".ogv" or ".3gp";
    internal static void Initialize(string profile){
        catalog=new(profile);root=catalog.Root;server=new();discovery=null;connecting=null;found=[];password="";
    }
    internal static void Stop(){
        server?.Dispose();
        lock(gate){session++;logins.Clear();}
        openFolder=null;
    }
    internal static bool IsNetwork(string key)=>root.Length!=0 && (key==root||key.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.Ordinal));
    internal static bool IsRoot(string key)=>key==Storage ||key==root;
    static SourceItem? Lookup(string path)=>catalog.Lookup(path);
    internal static string DisplayName(string path,string fallback) =>
        path==root?"네트워크":path==Storage?"헤드셋 저장소":Lookup(path)?.Name??fallback;
    internal static string FormatName(string path) => IsNetwork(path) ? Lookup(path)?.Name ?? path : path;
    internal static LibraryEntry[] Roots()=>[new(Storage,"헤드셋 저장소",true,default),new(Movies,"동영상",true,default),new(root,"네트워크",true,default)];
    internal static LibraryEntry[] List(string path){
        try{
            if(path==root)return catalog.Roots().Select(p=>Entry(p.Key,p.Value)).ToArray();
            var node=Lookup(path)??throw new IOException("네트워크 항목이 없습니다.");
            List<SourceItem> items;
            if(node.Service!=null)items=DlnaDirectory.Browse(node).GetAwaiter().GetResult();
            else {var uri=new Uri(node.Address);using var smb=OpenShare(uri);items=smb.List(uri);}
            return catalog.Store(path,items,fullListing:true).Select(p=>Entry(p.Key,p.Value)).ToArray();
        }catch(Exception ex)when(ex is not IOException){throw new IOException("네트워크 폴더를 열 수 없습니다.",ex);}
    }
    static LibraryEntry Entry(string key,SourceItem n)=>new(key,n.Name,n.Directory,n.Modified){SizeBytes=n.Directory?null:n.Size};
    internal static IEnumerable<string> Expand(string path) => catalog.Expand(path,List);
    internal static SmbShare OpenShare(Uri uri){
        ShareLogin? login;
        lock(gate)login=logins.Values.Where(x=>x.Root.IsBaseOf(uri)||x.Root==uri).OrderByDescending(x=>x.Root.AbsolutePath.Length).FirstOrDefault();
        return new(login??throw new IOException("네트워크 메뉴에서 SMB에 로그인하세요."),uri);
    }
    internal static string PlaybackPath(string path){
        if(!IsNetwork(path))return path;
        var item=catalog.ResolveDlna(path);
        return item.Address.StartsWith("smb:",StringComparison.OrdinalIgnoreCase)?server!.Url(item):item.Address;
    }
    internal static FileAttributes Inspect(string path)=>catalog.Inspect(path,(uri,directory)=>{
        using var smb=OpenShare(uri);
        if(directory)smb.OpenDirectory();else smb.OpenFile();
    });
    internal static bool Available(string path,bool directory){
        if(!IsNetwork(path))return directory?Directory.Exists(path):File.Exists(path);
        try{return Inspect(path).HasFlag(FileAttributes.Directory)==directory;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException){return false;}
    }
    internal static string DisplayPath(string path)=>catalog.DisplayPath(path);
    internal static IEnumerable<SourceCaption> Captions(string path){
        var item=Lookup(path);
        var captions=item?.Captions;
        if(item!=null && Uri.TryCreate(item.Address,UriKind.Absolute,out var uri) && uri.Scheme=="smb"){
            // Saved playlists can be opened without visiting their folder again.
            // Discover sidecars added on the NAS since the last listing.
            try{
                var parent=new Uri(uri,".");
                using var smb=OpenShare(parent);
                captions=smb.List(parent).FirstOrDefault(n=>n.Address==item.Address)?.Captions;
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException){ }
        }
        foreach(var caption in captions??[]){
            yield return caption.Address.StartsWith("smb:",StringComparison.OrdinalIgnoreCase)
                ? caption with{Address=server!.Url(new(caption.Name,caption.Address,false),caption.CompanionAddress)}:caption;
        }
    }
    internal static Stream? OpenMetadata(string path,CancellationToken cancel=default){
        if(!IsNetwork(path))return File.OpenRead(path);
        try{return RangeStream.Open(PlaybackPath(path),cancel);}catch(Exception e) when(!cancel.IsCancellationRequested && e is (HttpRequestException or IOException or OperationCanceledException)){return null;}
    }
    internal static string? ProfileKey(string path){
        var item=Lookup(path);
        return item?.ControlUrl!=null ? "dlna/"+Uri.EscapeDataString(item.ControlUrl)+"/"+Uri.EscapeDataString(item.ObjectId!) : item?.Address;
    }
    internal static string? LegacyAddress(string path)=>Lookup(path) is {} item ? item.FirstAddress??item.Address : null;

    internal static string? Import(string name,string address,bool directory){
        var uri=Android.Net.Uri.Parse(address);
        if(uri?.Scheme=="file")return uri.Path;
        if(uri?.Scheme=="dlna" && uri.GetQueryParameter("url") is string control)
            return Mount(new(name,control,true,Service:uri.GetQueryParameter("service"),ObjectId:uri.GetQueryParameter("id")));
        if(!Uri.TryCreate(address,UriKind.Absolute,out var remote) || remote.UserInfo.Length>0 ||
            remote.Scheme is not ("http" or "https" or "smb"))return null;
        return Mount(new(name,directory && remote.Scheme=="smb"?address.TrimEnd('/')+"/":address,directory));
    }
    static string Mount(SourceItem item){
        return catalog.Store(root,[item])[0].Key;
    }
    internal static void Show(Action<string> navigate){
        openFolder=navigate;pose=UI.PopupPose(Vec3.Zero);status="";
    }
    internal static bool Draw(){
        if(openFolder==null)return false;
        UI.WindowBegin("네트워크 및 저장소",ref pose,new Vec2(.48f,0));
        if(discovery?.IsCompleted==true){
            try{found=discovery.GetAwaiter().GetResult();status=found.Count==0?"발견한 서버가 없습니다.":"";}
            catch(Exception){status="DLNA 검색 실패";} discovery=null;
        }
        if(connecting?.IsCompleted==true){
            try{openFolder(connecting.GetAwaiter().GetResult());openFolder=null;}
            catch(Exception ex){status=ex.GetBaseException().Message;}connecting=null;
        }
        if(openFolder!=null){
            if(UI.Button("DLNA 검색")&&discovery==null){status="검색 중…";discovery=Task.Run(DlnaDirectory.Discover);}
            foreach(var item in found) {UI.PushId(item.Address);bool chosen=UI.Button(item.Name);UI.PopId();
                if(chosen){openFolder(Mount(item));openFolder=null;break;}}
        }
        if(openFolder!=null){
            UI.Label("SMB 공유 주소");UI.Input("share",ref address);
            UI.Label("사용자");UI.Input("user",ref user);UI.Label("암호");UI.Input("password",ref password,default,TextContext.Password);
            if(UI.Button("연결") && connecting==null){
                int currentSession=session;
                string input=address.Trim(),identity=user,pass=password;password="";status="연결 중…";
                connecting=Task.Run(()=>{
                    if(!Uri.TryCreate(input.TrimEnd('/')+"/",UriKind.Absolute,out var uri)||uri.Scheme!="smb"||uri.UserInfo.Length!=0||uri.AbsolutePath=="/")
                        throw new IOException("smb://서버/공유/ 형식으로 입력하세요.");
                    var account=identity.Split('\\',2);var login=new ShareLogin(uri,account.Length==2?account[0]:"",account[^1],pass);
                    using(var smb=new SmbShare(login,uri))smb.List(uri);
                    lock(gate){
                        if(session!=currentSession)throw new OperationCanceledException();
                        logins[uri.AbsoluteUri]=login;
                        return Mount(new(uri.Host+uri.AbsolutePath,uri.AbsoluteUri,true));
                    }
                });
            }
            if(OperatingSystem.IsAndroidVersionAtLeast(30) && !Android.OS.Environment.IsExternalStorageManager && UI.Button("로컬 파일 관리 권한")){
                var a=MainActivity.Current;
                var intent=new Android.Content.Intent(Android.Provider.Settings.ActionManageAppAllFilesAccessPermission,Android.Net.Uri.Parse("package:"+a.PackageName));
                if(intent.ResolveActivity(a.PackageManager!)!=null)a.RunOnUiThread(()=>a.StartActivity(intent));
                else status="헤드셋의 앱 설정에서 파일 관리 권한을 허용하세요.";
            }
            UI.Label(status);
            if(UI.Button("닫기")&&connecting==null){password="";openFolder=null;}
        }
        UI.WindowEnd();return true;
    }
}
