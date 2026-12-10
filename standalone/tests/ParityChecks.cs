using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace ParallaxPlayer;

internal static class ParityChecks
{
    static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidDataException(message);
    }

    internal static async Task Run(string profile)
    {
        foreach(var (keys,name) in new[]{("ㅎㅏㄴㄱㅡㄹ","한글"),("ㄱㅏㅂㅅ","값"),("ㄱㅏㅂㅅㅏ","갑사"),
            ("ㅇㅗㅣㄱㅜㄱ","외국"),("ㄲㅗㅊ","꽃"),("ㅆㅓ","써"),("ㄷㅏㄹㄱ","닭"),("ㄷㅏㄹㄱㅣ","달기")})
            Check(HangulComposer.Compose(keys)==name,"two-set composition "+name);
        Check(SmbShare.Visible(".lecture.mp4",SMBLibrary.FileAttributes.Normal),"ordinary dot-prefixed SMB video");
        foreach(var flag in new[]{SMBLibrary.FileAttributes.Hidden,SMBLibrary.FileAttributes.System,SMBLibrary.FileAttributes.ReparsePoint})
            Check(!SmbShare.Visible("Archive",SMBLibrary.FileAttributes.Directory|flag),"excluded SMB attribute "+flag);
        Check(!SmbShare.Visible("..",SMBLibrary.FileAttributes.Directory),"SMB parent entry");
        var names = new[] { "Lake.ko.smi", "Lake-en.srt", "Lake commentary.srt", "prefix Lake.srt",
            "Lake.srt", "LAKE.idx", "LAKE.sub", "different.srt", "Lake.txt" };
        var captions = ExternalSubtitles.ForVideo("Lake.mp4", names.Select(n => new SourceCaption(n,n)).ToArray());
        Check(captions.Select(c => c.Name).ToHashSet().SetEquals(names[..6]),
            "SMB subtitle extensions, fuzzy names and paired idx/sub");

        using var server = new TcpListener(IPAddress.Loopback,0);
        server.Start();
        string origin = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}";
        string title = "Lake", resource = "/first.mp4";
        bool removed = false, metadataSupported = true;
        int metadata = 0, blocks = 0, probes = 0, missing = 0;
        static byte[] Box(string type,params byte[][] parts)
        {
            byte[] size=new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(size,8+parts.Sum(p=>p.Length));
            return size.Concat(Encoding.ASCII.GetBytes(type)).Concat(parts.SelectMany(p=>p)).ToArray();
        }
        byte[] equi=new byte[20];equi[12]=equi[16]=0x40;
        var entry=Box("avc1",new byte[78],Box("st3d",new byte[]{0,0,0,0,2}),Box("sv3d",Box("proj",Box("equi",equi))));
        var sample=Box("stsd",new byte[8],entry);
        var handler=Box("hdlr",new byte[8],"vide"u8.ToArray());
        var movieHeader=Box("moov",Box("trak",Box("mdia",handler,Box("minf",Box("stbl",sample)))));
        var worker = Serve();
        try
        {
            var catalog = new NetworkCatalog(profile);
            var root = new SourceItem("Media",origin+"/control",true,Service:"urn:schemas-upnp-org:service:ContentDirectory:1",ObjectId:"0");
            string folder = catalog.Store(catalog.Root,[root])[0].Key;
            string savedPath = Path.Combine(folder,"old-Lake");
            var legacy = new SourceItem(title,origin+"/expired.mp4",false);
            new LibraryProfileFile<Dictionary<string,SourceItem>>(Path.Combine(profile,"network-sources.json"),() => new())
                .Update(all => { all[savedPath] = legacy; return all; });
            File.WriteAllBytes(savedPath,[]);
            var lists = new PlaylistStore(profile);
            lists.Add([savedPath]);
            await lists.SaveAsAsync("DLNA");
            catalog = new(profile);
            var recovered = catalog.ResolveDlna(savedPath);
            Check(recovered.ObjectId == "42" && recovered.Address == origin+resource &&
                recovered.FirstAddress == legacy.Address,"v2 playlist migrated before revisiting folder");
            Check(recovered.Modified == new DateTime(2025,4,5,1,30,0,DateTimeKind.Utc),"file timezone");
            var children = await DlnaDirectory.Browse(root);
            Check(recovered.Captions?.Length == 2 && recovered.Captions.Any(c=>c.Address==origin+"/caption"),
                "ASS/SSA subtitle resource and case-insensitive MIME");
            var sub = children.Single(n => n.Directory);
            Check(sub.Modified == new DateTime(2025,4,4,0,0,0,DateTimeKind.Utc),"folder date");
            string subKey = catalog.Store(folder,children,true).Single(p => p.Value.Directory).Key;
            Check(catalog.DisplayPath(subKey) == origin+"/control#ObjectID=43","folder remote path");
            resource = "/rotated.mp4"; title = "VR360_TB.mp4";
            lists = new(profile);
            Check(await lists.LoadAsync("DLNA") && lists.Current.Single().Path == savedPath,"persistent playlist key");
            catalog = new(profile);
            Check(catalog.ResolveDlna(savedPath).Address == origin+resource && metadata>0,"rotated URL via BrowseMetadata");
            Check(catalog.Inspect(savedPath,(_,_)=>throw new Exception()) == FileAttributes.Normal &&
                catalog.DisplayPath(savedPath) == origin+resource && catalog.Lookup(savedPath)?.Name == title,"availability and path");
            HeadsetSources.FormatName=path=>catalog.Lookup(path)?.Name??path;
            var renamedHint=FormatHint.FromFilename(savedPath);
            Check(renamedHint.View==Projection.VR360 && renamedHint.Layout==Packing.TB,"rename changes filename hint");
            metadataSupported = false;
            Check(catalog.ResolveDlna(savedPath).Address == origin+resource,"direct children fallback");
            removed = true;
            try { catalog.Inspect(savedPath,(_,_)=>throw new Exception()); throw new Exception("Removed DLNA object reported available"); }
            catch (FileNotFoundException) { Check(File.Exists(savedPath),"legacy local marker still present"); }

            Check(captions.Single(c=>c.Name=="LAKE.idx").CompanionAddress=="LAKE.sub","VobSub companion");
            using(var relay=new NetworkStreamServer())
            using(var http=new HttpClient())
            {
                string idx=relay.Url(new("Lake.idx","smb://nas/media/Lake.idx",false),"smb://nas/media/Lake.sub");
                using var companion=await http.GetAsync(new Uri(new Uri(idx),"Lake.sub"));
                using var unknown=await http.GetAsync(new Uri(new Uri(idx),"unlisted.sub"));
                Check(companion.IsSuccessStatusCode && unknown.StatusCode==HttpStatusCode.NotFound,"VobSub companion route");
            }

            var share = new SourceItem("Share","smb://nas/media/",true);
            string shareKey = catalog.Store(catalog.Root,[share])[0].Key;
            Check(catalog.Inspect(shareKey,(uri,isDir)=>Check(uri.AbsoluteUri==share.Address && isDir,"SMB directory")) ==
                FileAttributes.Directory && catalog.DisplayPath(shareKey)==share.Address,"SMB availability and path");

            LibraryEntry[] Entries(string parent, params SourceItem[] items) =>
                catalog.Store(parent,items).Select(p=>new LibraryEntry(p.Key,p.Value.Name,p.Value.Directory,default)).ToArray();
            var tree=Entries(shareKey,new("A",share.Address+"A/",true),new("A.mp4",share.Address+"A.mp4",false),
                new("Denied",share.Address+"Denied/",true));
            var nested=Entries(tree[0].Path,new SourceItem("Nested.mp4",share.Address+"A/Nested.mp4",false));
            LibraryEntry[] List(string path) => path==shareKey ? tree : path==tree[0].Path ? nested :
                throw new IOException("Browse",new UnauthorizedAccessException());
            Check(catalog.Expand(shareKey,List).SequenceEqual(new[]{tree[1].Path,nested[0].Path}),"global path order and denied child");
            try {catalog.Expand(tree[2].Path,List);throw new Exception("selected denied root skipped");}
            catch(IOException e) when(e.InnerException is UnauthorizedAccessException){}
            var mp4=ProjectionMetadata.Read(origin+"/movie");
            Check(mp4.View==Projection.VR180 && mp4.Layout==Packing.SBS,"HTTP 200 sv3d/st3d metadata");
            foreach(string mode in new[]{"full","chunked"}){
                using var sequential=RangeStream.Open(origin+"/"+mode) ?? throw new Exception("Missing HTTP 200 body");
                Check(sequential.Length==Fixture.Data.Length,"HTTP 200 length");
                sequential.Seek(-23,SeekOrigin.End);
                Check(sequential.ReadByte()==Fixture.Data[^23],"HTTP 200 tail");
                sequential.Position=17;
                Check(sequential.ReadByte()==Fixture.Data[17],"HTTP 200 rewind");
            }

            using var remote = RangeStream.Open(origin+"/bytes") ?? throw new Exception("Missing range stream");
            remote.Position=97;
            byte[] actual=new byte[70000];
            remote.ReadExactly(actual);
            Check(actual.SequenceEqual(Fixture.Data.Skip(97).Take(actual.Length)) && blocks==3 && probes>=2,
                "reset before headers and partial block, identical retry offset and complete data");
            try { RangeStream.CheckAvailable(origin+"/missing"); throw new Exception("Missing resource accepted"); }
            catch (FileNotFoundException) { Check(missing==1,"404 should be terminal"); }
            Console.WriteLine("PASS: DLNA migration, rename, ASS/SSA, availability and folder order; SMB attributes and sidecars; HTTP 200 MP4 metadata, chunked rewinds and 206 retries.");
        }
        finally { server.Stop(); await worker.WaitAsync(TimeSpan.FromSeconds(12)); }

        async Task Serve()
        {
            while(true)
            {
                TcpClient client;
                try { client=await server.AcceptTcpClientAsync(); }
                catch(SocketException) { return; }
                catch(InvalidOperationException) { return; }
                using(client)
                {
                    client.Client.LingerState=new(false,0);
                    using var stream=client.GetStream();
                    using var reader=new StreamReader(stream,Encoding.UTF8,leaveOpen:true);
                    string? line=await reader.ReadLineAsync();
                    if(line==null)continue;
                    int size=0; string range="";
                    while(await reader.ReadLineAsync() is {Length:>0} header)
                    {
                        if(header.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)) size=int.Parse(header[15..]);
                        if(header.StartsWith("Range:",StringComparison.OrdinalIgnoreCase)) range=header[6..].Trim();
                    }
                    if(line.StartsWith("POST "))
                    {
                        char[] body=new char[size];
                        Check(await reader.ReadBlockAsync(body)==size,"SOAP body");
                        var request=XDocument.Parse(new string(body));
                        bool single=request.Descendants("BrowseFlag").Single().Value=="BrowseMetadata";
                        if(single)metadata++;
                        if(single && !metadataSupported){await Reply("500 Unsupported",ReadOnlyMemory<byte>.Empty);continue;}
                        XElement movie=new("item",new XAttribute("id","42"),new XElement("title",title),
                            new XElement("date","2025-04-05T10:30:00+09:00"),new XElement("class","object.item.videoItem"),
                            new XElement("res",new XAttribute("protocolInfo","http-get:*:video/mp4:*"),resource));
                        movie.AddFirst(new XElement("res",new XAttribute("protocolInfo","http-get:*:TEXT/X-SSA:*"),"/caption"));
                        movie.AddFirst(new XElement("res",new XAttribute("protocolInfo","http-get:*:application/octet-stream:*"),"/Lake.ass"));
                        var didl=new XElement("DIDL");
                        if(!removed && (!single || request.Descendants("ObjectID").Single().Value=="42"))didl.Add(movie);
                        if(!single)didl.Add(new XElement("container",new XAttribute("id","43"),new XElement("title","Archive"),new XElement("date","2025-04-04")));
                        int count=didl.Elements().Count();
                        var result=new XElement("BrowseResponse",new XElement("Result",didl.ToString()),
                            new XElement("NumberReturned",count),new XElement("TotalMatches",count));
                        await Reply("200 OK",Encoding.UTF8.GetBytes(new XElement("Envelope",result).ToString()));
                    }
                    else if(line.Contains(" /movie "))await Reply("200 OK",movieHeader);
                    else if(line.Contains(" /full "))await Reply("200 OK",Fixture.Data);
                    else if(line.Contains(" /chunked ")){
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n{Fixture.Data.Length:X}\r\n"));
                        await stream.WriteAsync(Fixture.Data);
                        await stream.WriteAsync("\r\n0\r\n\r\n"u8.ToArray());
                    }
                    else if(line.Contains(" /missing ")) { missing++; await Reply("404 Not Found",ReadOnlyMemory<byte>.Empty); }
                    else
                    {
                        var limits=range["bytes=".Length..].Split('-');
                        int start=int.Parse(limits[0]), end=int.Parse(limits[1]);
                        bool testBytes=line.Contains(" /bytes ");
                        if(testBytes && end==0 && ++probes==1){client.Client.LingerState=new(true,0);continue;}
                        bool truncate=testBytes && end>0 && ++blocks==1;
                        int length=end-start+1;
                        await Reply("206 Partial Content",Fixture.Data.AsMemory(start,truncate?17:length),
                            $"Content-Range: bytes {start}-{end}/{Fixture.Data.Length}\r\n",length);
                    }
                    async Task Reply(string status,ReadOnlyMemory<byte> data,string headers="",int? declared=null)
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{headers}Content-Length: {declared??data.Length}\r\nConnection: close\r\n\r\n"));
                        if(!data.IsEmpty)await stream.WriteAsync(data);
                    }
                }
            }
        }
    }
}
