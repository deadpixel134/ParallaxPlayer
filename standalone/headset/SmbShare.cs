using SMBLibrary;
using SMBLibrary.Client;
using SmbAttr=SMBLibrary.FileAttributes;
namespace ParallaxPlayer;
internal sealed record ShareLogin(Uri Root,string Domain,string User,string Password);
internal sealed class SmbShare:IDisposable {
    readonly SMB2Client client=new();
    readonly ISMBFileStore store;
    readonly string path;
    object? file;
    public SmbShare(ShareLogin login,Uri item){
        if(!login.Root.IsBaseOf(item) && login.Root!=item)throw new IOException("공유 폴더 로그인이 필요합니다.");
        var parts=item.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if(parts.Length==0 || parts.Any(p=>p is "." or ".." || p.Contains('\\')||p.Contains('/')))throw new IOException("공유 경로가 올바르지 않습니다.");
        path=string.Join('\\',parts.Skip(1));
        try{
            if(!client.Connect(item.Host,SMBTransportType.DirectTCPTransport))throw new IOException("SMB 서버 연결 실패");
            Check(client.Login(login.Domain,login.User,login.Password));
            store=client.TreeConnect(parts[0],out var status);Check(status);
        }catch{client.Disconnect();throw;}
    }
    static void Check(NTStatus code){
        if(code==NTStatus.STATUS_ACCESS_DENIED)throw new UnauthorizedAccessException("SMB "+code);
        if(code is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE)
            throw new FileNotFoundException("SMB "+code);
        if(code!=NTStatus.STATUS_SUCCESS)throw new IOException("SMB "+code);
    }
    void Open(bool directory){
        Check(store.CreateFile(out file,out _,path,AccessMask.GENERIC_READ|AccessMask.SYNCHRONIZE,
            directory?SmbAttr.Directory:SmbAttr.Normal,ShareAccess.Read|ShareAccess.Write|ShareAccess.Delete,
            CreateDisposition.FILE_OPEN,(directory?CreateOptions.FILE_DIRECTORY_FILE:CreateOptions.FILE_NON_DIRECTORY_FILE)|CreateOptions.FILE_SYNCHRONOUS_IO_ALERT,null));
    }
    internal static bool Visible(string name,SmbAttr attributes) =>
        name is not ("." or "..") && name.IndexOfAny(['/', '\\'])<0 &&
        (attributes & (SmbAttr.Hidden | SmbAttr.System | SmbAttr.ReparsePoint))==0;

    internal List<SourceItem> List(Uri parent){
        Open(true);
        var status=store.QueryDirectory(out var rows,file,"*",FileInformationClass.FileDirectoryInformation);
        if(status!=NTStatus.STATUS_NO_MORE_FILES && status!=NTStatus.STATUS_NO_SUCH_FILE)Check(status);
        List<SourceItem> entries=[];
        var subtitles=new List<SourceCaption>();
        foreach(var row in rows.OfType<FileDirectoryInformation>()){
            if(!Visible(row.FileName,row.FileAttributes))continue;
            bool folder=row.FileAttributes.HasFlag(SmbAttr.Directory);
            string url=new Uri(parent,Uri.EscapeDataString(row.FileName)+(folder?"/":"")).AbsoluteUri;
            if(!folder && !HeadsetSources.Video(row.FileName)){
                if(ExternalSubtitles.IsSubtitle(row.FileName))
                    subtitles.Add(new(row.FileName,url));
                continue;
            }
            entries.Add(new(row.FileName,url,folder,row.EndOfFile,row.LastWriteTime));
        }
        if(subtitles.Count==0)return entries;
        return entries.Select(item=>{
            if(item.Directory)return item;
            var matches=ExternalSubtitles.ForVideo(item.Name,subtitles);
            return matches.Length>0?item with{Captions=matches}:item;
        }).ToList();
    }
    internal void OpenDirectory()=>Open(true);
    internal void OpenFile()=>Open(false);
    internal long Length(){
        Check(store.GetFileInformation(out FileInformation info,file,FileInformationClass.FileStandardInformation));
        return ((FileStandardInformation)info).EndOfFile;
    }
    internal byte[] Read(long offset,int count) {
        var status=store.ReadFile(out var data,file,offset,(int)Math.Min(client.MaxReadSize,count));
        if(status==NTStatus.STATUS_END_OF_FILE)return [];
        Check(status);return data;
    }
    public void Dispose(){try{if(file!=null)store.CloseFile(file);store.Disconnect();client.Logoff();}finally{client.Disconnect();}}
}
