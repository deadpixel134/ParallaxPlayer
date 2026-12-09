using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace ParallaxPlayer;

internal sealed class Journal : IDisposable
{
    readonly record struct Entry(double seconds,long clock,string kind,object data);
    readonly Stopwatch elapsed=Stopwatch.StartNew();
    readonly Channel<Entry> queue=Channel.CreateBounded<Entry>(4096);
    readonly Task writer;
    readonly bool capture;
    int overflow;
    public Journal(string? path)
    {
        capture=path!=null;
        if(path!=null)Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        StreamWriter? stream=null;
        if(path!=null)
        {
            string candidate=path;
            for(int i=1;;i++)
            {
                try {stream=new(new FileStream(candidate,FileMode.CreateNew,FileAccess.Write,FileShare.Read));break;}
                catch(IOException) when(File.Exists(candidate))
                {candidate=Path.Combine(Path.GetDirectoryName(path)??"",Path.GetFileNameWithoutExtension(path)+"."+i+Path.GetExtension(path));}
            }
            Console.WriteLine($"Diagnostic log: {Path.GetFullPath(candidate)}");
        }
        writer=Write(stream);
    }
    public void Event(string kind,object data)
    {
        if(!capture && kind is "fixture-marker" or "sample")return;
        if(!queue.Writer.TryWrite(new(elapsed.Elapsed.TotalSeconds,Stopwatch.GetTimestamp(),kind,data)))
            Interlocked.Increment(ref overflow);
    }
    async Task Write(StreamWriter? stream)
    {
        using(stream)
        {
            double lastFlush=0;
            await foreach(var row in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                string json=JsonSerializer.Serialize(row);
                bool verbose=row.kind is "fixture-marker" or "sample";
                stream?.WriteLine(json);
                if(!verbose)Console.WriteLine(json);
                if(stream!=null && (!verbose || row.seconds-lastFlush>.25)) {stream.Flush();lastFlush=row.seconds;}
            }
            if(overflow!=0)
            {
                string json=JsonSerializer.Serialize(new {kind="journal-overflow",dropped=overflow});
                stream?.WriteLine(json);Console.Error.WriteLine(json);
            }
        }
    }
    public void Dispose() { queue.Writer.Complete(); writer.GetAwaiter().GetResult(); }
}
