using System.Net;
using System.Net.Http.Headers;
namespace ParallaxPlayer;
internal sealed class RangeStream:Stream {
    static readonly HttpClient http=new(){Timeout=TimeSpan.FromSeconds(10)};
    readonly string url; readonly long length; readonly CancellationToken cancel;
    long position,start=-1;byte[] block=[];
    RangeStream(string url,long length,CancellationToken cancel){this.url=url;this.length=length;this.cancel=cancel;}
    static HttpResponseMessage Request(string url,long first,long last,CancellationToken cancel=default){
        return RetryRead(() => Send(url,first,last,cancel));
    }
    static HttpResponseMessage Send(string url,long first,long last,CancellationToken cancel=default){
        using var req=new HttpRequestMessage(HttpMethod.Get,url);
        req.Headers.Range=new RangeHeaderValue(first,last);
        return http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,cancel).GetAwaiter().GetResult();
    }
    // GET with a byte range is idempotent. Never commit a partial block or retry HTTP status errors.
    static T RetryRead<T>(Func<T> read){
        try{return read();}
        catch(Exception ex) when(ex is HttpRequestException {StatusCode:null} or EndOfStreamException or HttpIOException {HttpRequestError:HttpRequestError.ResponseEnded} ||
            ex is IOException {InnerException:System.Net.Sockets.SocketException}){
            return read();
        }
    }
    internal static void CheckAvailable(string url){
        try{
            using var result=Request(url,0,0);
            if(result.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)throw new FileNotFoundException();
            result.EnsureSuccessStatusCode();
        }catch(Exception e)when(e is HttpRequestException or OperationCanceledException){
            throw new IOException("네트워크 영상에 접근할 수 없습니다.",e);
        }
    }
    internal static Stream? Open(string url,CancellationToken cancel=default){
        var res=Request(url,0,0,cancel);
        if(res.StatusCode==HttpStatusCode.OK){
            try{return new SequentialResponse(res,cancel);}
            catch{res.Dispose();throw;}
        }
        using(res){
            return res.StatusCode==HttpStatusCode.PartialContent && res.Content.Headers.ContentRange?.Length is long n && n>0
                ? new RangeStream(url,n,cancel):null;
        }
    }
    public override int Read(byte[] bytes,int at,int count){
        if(position>=length||count==0)return 0;
        if(start<0||position<start||position>=start+block.Length){
            block=RetryRead(ReadBlock);start=position;
        }
        int n=Math.Min(count,(int)(start+block.Length-position));Array.Copy(block,position-start,bytes,at,n);position+=n;return n;
    }
    byte[] ReadBlock(){
        using var res=Send(url,position,Math.Min(length-1,position+65535),cancel);
        var range=res.Content.Headers.ContentRange;
        if(res.StatusCode!=HttpStatusCode.PartialContent||range?.From!=position||range.Length!=length ||
            range.To is not long last || last<position || last>=length || last-position>=65536)
            throw new InvalidDataException("원격 서버의 응답 범위가 올바르지 않습니다.");
        byte[] next=new byte[checked((int)(last-position+1))];
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var stream=res.Content.ReadAsStreamAsync(timeout.Token).GetAwaiter().GetResult();
        stream.ReadExactlyAsync(next,timeout.Token).AsTask().GetAwaiter().GetResult();
        return next;
    }
    public override long Seek(long offset,SeekOrigin origin){Position=(origin==SeekOrigin.Current?position:origin==SeekOrigin.End?length:0)+offset;return position;}
    public override long Position{get=>position;set=>position=value>=0?value:throw new IOException();}
    public override long Length=>length;public override bool CanRead=>true;public override bool CanSeek=>true;public override bool CanWrite=>false;
    public override void Flush(){} public override void Write(byte[] b,int o,int n)=>throw new NotSupportedException();
    public override void SetLength(long n)=>throw new NotSupportedException();
}

// Servers may ignore Range and send the complete object. Keep a seekable prefix
// on disk so reading an early header from a large video can finish immediately.
internal sealed class SequentialResponse : Stream
{
    readonly HttpResponseMessage response;
    readonly Stream body;
    readonly FileStream cache;
    readonly CancellationToken cancel;
    readonly long? declaredLength;
    readonly byte[] buffer = new byte[65536];
    long position;
    bool ended;

    internal SequentialResponse(HttpResponseMessage response,CancellationToken cancel)
    {
        this.response=response;
        this.cancel=cancel;
        declaredLength=response.Content.Headers.ContentLength;
        body=response.Content.ReadAsStreamAsync(cancel).GetAwaiter().GetResult();
        cache=new FileStream(Path.Combine(Path.GetTempPath(),Path.GetRandomFileName()),
            FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);
    }

    void Fill(long end)
    {
        while(!ended && cache.Length<end)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            int count=(int)Math.Min(buffer.Length,end-cache.Length);
            int read=body.ReadAsync(buffer.AsMemory(0,count),timeout.Token).AsTask().GetAwaiter().GetResult();
            if(read==0)
            {
                ended=true;
                if(declaredLength is long expected && cache.Length!=expected)throw new EndOfStreamException();
                break;
            }
            cache.Position=cache.Length;
            cache.Write(buffer,0,read);
        }
    }

    public override long Length { get { if(declaredLength is long n)return n; Fill(long.MaxValue);return cache.Length; } }
    public override int Read(byte[] bytes,int at,int count)
    {
        cancel.ThrowIfCancellationRequested();
        if(count==0 || declaredLength is long n && position>=n)return 0;
        Fill(checked(position+count));
        cache.Position=position;
        int read=cache.Read(bytes,at,count);
        position+=read;
        return read;
    }
    public override long Position {get=>position;set=>position=value>=0?value:throw new IOException();}
    public override long Seek(long offset,SeekOrigin origin)
    {
        Position=checked(offset+(origin switch {SeekOrigin.Current=>Position,SeekOrigin.End=>Length,
            SeekOrigin.Begin=>0,_=>throw new ArgumentOutOfRangeException(nameof(origin))}));
        return Position;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){try{cache.Dispose();}finally{response.Dispose();}}
        base.Dispose(disposing);
    }
    public override bool CanRead=>true;
    public override bool CanSeek=>true;
    public override bool CanWrite=>false;
    public override void Flush(){}
    public override void Write(byte[] b,int o,int n)=>throw new NotSupportedException();
    public override void SetLength(long n)=>throw new NotSupportedException();
}
