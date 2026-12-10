using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ParallaxPlayer;
// Each playback or probe gets an independent seekable SMB handle. The URL is valid only in this process.
internal sealed class NetworkStreamServer:IDisposable {
    readonly TcpListener listener=new(IPAddress.Loopback,0);
    readonly CancellationTokenSource stop=new();
    readonly ConcurrentDictionary<string,SourceItem> files=new();
    readonly string secret=Guid.NewGuid().ToString("N");
    internal NetworkStreamServer(){listener.Start();_=Accept();}
    internal string Url(SourceItem file,string? companionAddress=null){
        var key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(file.Address)));
        string name=Uri.EscapeDataString(file.Name);
        files[key+"/"+file.Name]=file;
        if(companionAddress!=null){
            string companion=Path.ChangeExtension(file.Name,".sub");
            files[key+"/"+companion]=new(companion,companionAddress,false);
        }
        return $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{secret}/{key}/{name}";
    }
    async Task Accept(){try{while(!stop.IsCancellationRequested){
        var client=await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);_=Task.Run(()=>Serve(client));
    }}catch(Exception)when(stop.IsCancellationRequested){}}
    async Task Serve(TcpClient client){
        using(client)try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,false,2048,true);
            var line=await reader.ReadLineAsync(timeout.Token);
            var request=line?.Split(' ');
            async Task Header(string s)=>await stream.WriteAsync(Encoding.ASCII.GetBytes(s+"\r\nConnection: close\r\n\r\n"),stop.Token);
            if(request is not {Length:3} || request[0] is not ("GET" or "HEAD"))return;
            var path=request[1].Split('/');
            if(path.Length!=4||path[1]!=secret||!files.TryGetValue(path[2]+"/"+Uri.UnescapeDataString(path[3]),out var item)){await Header("HTTP/1.1 404 Not Found");return;}
            System.Net.Http.Headers.RangeItemHeaderValue? spec=null;
            for(int i=0;;i++){
                line=await reader.ReadLineAsync(timeout.Token);
                if(string.IsNullOrEmpty(line))break;
                if(i>=64){await Header("HTTP/1.1 431 Request Header Fields Too Large");return;}
                if(!line.StartsWith("Range:",StringComparison.OrdinalIgnoreCase))continue;
                if(!System.Net.Http.Headers.RangeHeaderValue.TryParse(line[6..].Trim(),out var range)||
                    !range.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase)||range.Ranges.Count!=1){
                    await Header("HTTP/1.1 400 Bad Request");return;
                }
                spec=range.Ranges.First();
            }
            using var source=HeadsetSources.OpenShare(new Uri(item.Address));
            source.OpenFile();
            long size=source.Length();
            bool partial=spec!=null;
            long start=spec?.From??(partial?Math.Max(0,size-spec!.To!.Value):0);
            long end=spec?.From!=null?Math.Min(size-1,spec.To??(size-1)):size-1;
            if(partial&&(start>=size||start>end)){await Header($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{size}");return;}
            var status=partial?$"206 Partial Content\r\nContent-Range: bytes {start}-{end}/{size}":"200 OK";
            await Header($"HTTP/1.1 {status}\r\nAccept-Ranges: bytes\r\nContent-Length: {end-start+1}\r\nContent-Type: application/octet-stream");
            if(request[0]=="HEAD")return;
            while(start<=end && !stop.IsCancellationRequested){
                var data=source.Read(start,(int)Math.Min(256*1024,end-start+1));
                if(data.Length==0)break;
                await stream.WriteAsync(data,stop.Token);start+=data.Length;
            }
        }catch(Exception e)when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException){
            if(e is not OperationCanceledException) System.Diagnostics.Debug.WriteLine(e.Message);
        }
        finally{
            // Send FIN after pending bytes, including short range and HEAD responses.
            try { client.Client.Shutdown(SocketShutdown.Send); } catch(SocketException) { }
        }
    }
    public void Dispose(){stop.Cancel();listener.Stop();}
}
