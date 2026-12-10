using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using ParallaxPlayer;

static void Check(bool ok,string name)
{
    if(!ok)throw new InvalidDataException(name);
}

using var http = new HttpClient {Timeout=TimeSpan.FromSeconds(10)};
using var server = new NetworkStreamServer();
var video = new SourceItem("한글 영상.mp4","smb://nas/media/movie.mp4",false);
string address=server.Url(video);
using(var request=new HttpRequestMessage(HttpMethod.Head,address))
using(var head=await http.SendAsync(request))
    Check(head.IsSuccessStatusCode && head.Content.Headers.ContentLength==Fixture.Data.Length,"HEAD size");
using(var remote=RangeStream.Open(address)!)
{
    byte[] bytes=new byte[70000];
    remote.Seek(1009,SeekOrigin.Begin);
    remote.ReadExactly(bytes);
    Check(bytes.SequenceEqual(Fixture.Data.Skip(1009).Take(bytes.Length)),"multiple ranges");
    remote.Seek(-90,SeekOrigin.End);
    Check(remote.Read(bytes,1,100)==90 && bytes.AsSpan(1,90).SequenceEqual(Fixture.Data.AsSpan(^90)),"seek from end");
    remote.Position=15;
    Check(remote.ReadByte()==Fixture.Data[15],"backward seek");
}
using(var req = new HttpRequestMessage(HttpMethod.Get,address))
{
    req.Headers.Range=new RangeHeaderValue(Fixture.Data.Length,null);
    using var invalid=await http.SendAsync(req);
    Check(invalid.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable,"range beyond EOF");
}

using var control = new TcpListener(IPAddress.Loopback,0);
control.Start();
var endpoint=$"http://127.0.0.1:{((IPEndPoint)control.LocalEndpoint).Port}/browse";
const string service="urn:schemas-upnp-org:service:ContentDirectory:1";
var didl=new[]{
    "<container id='abc'><title>보관함</title></container><item id='audio'><title>song</title><class>object.item.audioItem</class></item>",
    "<item id='movie'><title>영상</title><class>object.item.videoItem</class><res protocolInfo='http-get:*:video/mp4:*' size='42'>/movie.mp4</res><CaptionInfoEx>/subtitles.ko.srt</CaptionInfoEx></item>"
};
async Task Respond()
{
    for(int page=0;page<2;page++)
    {
        using var client=await control.AcceptTcpClientAsync();
        using var stream=client.GetStream();
        using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
        int length=0;
        while(await reader.ReadLineAsync() is {Length:>0} header)
            if(header.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(header[15..]);
        var request=new char[length];Check(await reader.ReadBlockAsync(request)==length,"SOAP request body");
        var doc=XDocument.Parse(new string(request));
        Check(doc.Descendants("ObjectID").Single().Value=="root-123","container id");
        Check(doc.Descendants("StartingIndex").Single().Value==(page==0?"0":"2"),"page offset");
        var body=new XElement("Envelope",new XElement("BrowseResponse",
            new XElement("Result","<DIDL>"+didl[page]+"</DIDL>"),
            new XElement("NumberReturned",page==0?2:1),new XElement("TotalMatches",3)));
        var bytes=Encoding.UTF8.GetBytes(body.ToString());
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/xml; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(bytes);
    }
}
var responder=Respond();
var nodes=await DlnaDirectory.Browse(new("test",endpoint,true,Service:service,ObjectId:"root-123"));
await responder;
Check(nodes.Count==2 && nodes[0].Directory && nodes[0].ObjectId=="abc" &&
    nodes[1].Name=="영상" && nodes[1].Size==42 && nodes[1].Captions?.Single().Address.EndsWith(".ko.srt")==true && nodes[1].Address.EndsWith("/movie.mp4"),"DLNA result");
var work=Directory.CreateTempSubdirectory("headset-media-");
try {
    await ParityChecks.Run(work.FullName);
    HeadsetSources.Storage=Directory.CreateDirectory(Path.Combine(work.FullName,"storage")).FullName;
    using var library=new MediaLibrary(Path.Combine(work.FullName,"profile"));
    var folder=Directory.CreateDirectory(Path.Combine(HeadsetSources.Storage,"여행")).FullName;
    var local=Path.Combine(HeadsetSources.Storage,"시작.mp4");
    var nested=Path.Combine(folder,"산책.mkv");
    File.WriteAllText(local,"first");File.WriteAllText(nested,"second");
    File.WriteAllText(Path.Combine(folder,"text.txt"),"skip");
    Check(await library.AppendSelectionAsync([local,folder,nested])==2,"mixed append");
    await library.Playlists.SaveAsAsync("여행 목록");
    library.Playlists.Clear();
    Check(await library.Playlists.LoadAsync("여행 목록") &&
        library.Playlists.Current.Select(x=>x.Path).SequenceEqual([local,nested]),"playlist reopen");
    await library.NavigateAsync(HeadsetSources.Storage);
    library.SetSelection([local,folder],local);
    var ticket=library.PrepareRecycle([local,folder])!;
    var moved=await library.RecycleAsync(ticket);
    Check(moved.Count==2 && moved.All(x=>x.Status==RecycleStatus.Recycled),"trash confirmation");
    Check(moved.Any(x=>x.RecycledPath!=null && File.Exists(Path.Combine(x.RecycledPath,"산책.mkv"))),"nested file retained in trash");
} finally {work.Delete(true);}
Console.WriteLine("PASS: Android library mixed selection, named playlist restoration and reversible file/folder moves.");
Console.WriteLine("PASS: HTTP HEAD and byte ranges, block reads, backward seeks, EOF, paginated DLNA browse, video filtering and URLs.");

namespace ParallaxPlayer
{
    internal enum Projection { Flat, VR180, VR360, Fisheye, Fisheye360 }
    internal enum Packing { Mono, SBS, TB }
    internal static class HeadsetSources
    {
        internal static bool Video(string name)=>name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase);
        internal static Func<string,string> FormatName = path=>path;
        internal static Stream? OpenMetadata(string path,CancellationToken cancel) => RangeStream.Open(path,cancel);
        internal static string Storage="";
        internal static string CanonicalPath(string path)=>Path.GetFullPath(path);
        internal static bool IsNetwork(string path)=>false;
        internal static FileAttributes Inspect(string path)=>throw new NotSupportedException();
        internal static bool IsRoot(string path)=>path==Storage;
        internal static LibraryEntry[] Roots()=>[];
        internal static LibraryEntry[] List(string path)=>throw new NotSupportedException();
        internal static IEnumerable<string> Expand(string path)=>throw new NotSupportedException();
        internal static string DisplayName(string path,string name)=>name;
        internal static Fixture OpenShare(Uri uri)=>new();
    }
    internal static class AndroidArtwork { internal static TimeSpan? Duration(string path)=>null; }
    internal sealed class Fixture:IDisposable
    {
        internal static readonly byte[] Data=Enumerable.Range(0,200000).Select(i=>(byte)(i*7)).ToArray();
        internal long Length()=>Data.Length;
        internal void OpenFile(){}
        internal byte[] Read(long offset,int count)=>Data.AsSpan((int)offset,Math.Min(count,127)).ToArray();
        public void Dispose(){}
    }
}
