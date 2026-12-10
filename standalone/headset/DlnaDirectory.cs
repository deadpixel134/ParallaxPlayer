using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ParallaxPlayer;
internal sealed record SourceCaption(string Name,string Address,string? CompanionAddress=null);
internal sealed record SourceItem(string Name,string Address,bool Directory,long? Size=null,DateTime Modified=default,
    string? Service=null,string? ObjectId=null,SourceCaption[]? Captions=null,string? ControlUrl=null,string? FirstAddress=null)
{
    internal string Endpoint => ControlUrl ?? Address;
    internal string DisplayAddress => Directory && Service != null
        ? new UriBuilder(Endpoint) { Fragment = "ObjectID=" + Uri.EscapeDataString(ObjectId ?? "0") }.Uri.AbsoluteUri
        : Address;
}

internal static class DlnaDirectory
{
    const string Target="urn:schemas-upnp-org:device:MediaServer:1";
    static readonly HttpClient http=new(){Timeout=TimeSpan.FromSeconds(8)};
    static XDocument Parse(string value){
        using var reader=XmlReader.Create(new StringReader(value),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=8*1024*1024});
        return XDocument.Load(reader);
    }
    static string Field(XContainer parent,string key)=>parent.Elements().FirstOrDefault(e=>e.Name.LocalName==key)?.Value??"";
    static Uri Http(Uri root,string endpoint){
        var url=new Uri(root,endpoint);
        if(url.Scheme is not ("http" or "https")) throw new IOException("지원하지 않는 서버 주소입니다.");
        return url;
    }
    internal static async Task<List<SourceItem>> Discover(){
        using var sock=new UdpClient(AddressFamily.InterNetwork);
        var message=Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {Target}\r\n\r\n");
        await sock.SendAsync(message,new IPEndPoint(IPAddress.Parse("239.255.255.250"),1900));
        using var timeout=new CancellationTokenSource(2500);
        HashSet<string> locations=[];
        try{while(true){
            var result=await sock.ReceiveAsync(timeout.Token);
            foreach(var line in Encoding.ASCII.GetString(result.Buffer).Split("\r\n"))
                if(line.StartsWith("LOCATION:",StringComparison.OrdinalIgnoreCase))locations.Add(line[9..].Trim());
        }}catch(OperationCanceledException){}
        List<SourceItem> servers=[];
        foreach(var loc in locations){
            try{
                var uri=new Uri(loc); var doc=Parse(await http.GetStringAsync(Http(uri,"")));
                var root=doc.Root!;if(Field(root,"URLBase") is {Length:>0} b)uri=Http(uri,b);
                foreach(var device in root.Descendants().Where(e=>e.Name.LocalName=="device"))
                foreach(var service in device.Elements().Where(e=>e.Name.LocalName=="serviceList").Elements()){
                    var type=Field(service,"serviceType");
                    if(type.StartsWith("urn:schemas-upnp-org:service:ContentDirectory:",StringComparison.Ordinal)){
                        servers.Add(new(Field(device,"friendlyName"),Http(uri,Field(service,"controlURL")).AbsoluteUri,true,Service:type,ObjectId:"0"));break;
                    }
                }
            }catch(Exception e) when(e is HttpRequestException or XmlException or IOException or UriFormatException or OperationCanceledException){}
        }
        return servers;
    }
    internal static async Task<List<SourceItem>> Browse(SourceItem parent,bool metadata=false){
        XNamespace soap="http://schemas.xmlsoap.org/soap/envelope/", service=parent.Service!;
        int offset=0;
        List<SourceItem> items=[];
        HashSet<string> seen=[];
        while(true){
            var body=new XElement(soap+"Envelope",new XAttribute(XNamespace.Xmlns+"s",soap),
                new XAttribute(soap+"encodingStyle","http://schemas.xmlsoap.org/soap/encoding/"),new XElement(soap+"Body",
                new XElement(service+"Browse",new XAttribute(XNamespace.Xmlns+"u",service),new XElement("ObjectID",parent.ObjectId),
                new XElement("BrowseFlag",metadata?"BrowseMetadata":"BrowseDirectChildren"),new XElement("Filter","*"),new XElement("StartingIndex",offset),
                new XElement("RequestedCount",100),new XElement("SortCriteria"))));
            using var request=new HttpRequestMessage(HttpMethod.Post,parent.Endpoint){
                Content=new StringContent(body.ToString(),Encoding.UTF8,"text/xml")};
            request.Headers.TryAddWithoutValidation("SOAPACTION",$"\"{service}#Browse\"");
            using var reply=await http.SendAsync(request);reply.EnsureSuccessStatusCode();
            var result=Parse(await reply.Content.ReadAsStringAsync()).Descendants().FirstOrDefault(e=>e.Name.LocalName=="BrowseResponse")
                ?? throw new InvalidDataException("서버가 폴더 탐색 요청을 처리하지 못했습니다.");
            var didl=Field(result,"Result");
            if(string.IsNullOrEmpty(didl))break;
            int before=seen.Count;
            foreach(var node in Parse(didl).Root!.Elements()){
                string? id=(string?)node.Attribute("id");if(id==null||!seen.Add(id))continue;
                string name=Field(node,"title");
                DateTime modified=DateTimeOffset.TryParse(Field(node,"date"),CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var date)?date.UtcDateTime:default;
                if(node.Name.LocalName=="container")
                    items.Add(new(name,parent.Endpoint,true,Modified:modified,Service:parent.Service,ObjectId:id));
                else if(Field(node,"class").StartsWith("object.item.videoItem",StringComparison.Ordinal) || HeadsetSources.Video(name)){
                    var resources=node.Elements().Where(e=>e.Name.LocalName=="res" &&
                        ((string?)e.Attribute("protocolInfo"))?.StartsWith("http-get:",StringComparison.OrdinalIgnoreCase)==true).ToList();
                    static string Mime(XElement e)=>((string?)e.Attribute("protocolInfo"))?.Split(':').ElementAtOrDefault(2)?.Split(';')[0].Trim().ToLowerInvariant()??"";
                    var baseUri=new Uri(parent.Endpoint);
                    bool Caption(XElement e) => Mime(e) is "text/srt" or "text/vtt" or "application/x-subrip" or "text/plain"
                        or "text/x-ssa" or "text/x-ass" or "application/x-ssa" or "application/x-ass" or "text/ssa" or "text/ass"
                        or "application/x-sami" || (Uri.TryCreate(baseUri,e.Value,out var u) && ExternalSubtitles.IsSubtitle(u.AbsolutePath));
                    var res=resources.FirstOrDefault(e=>Mime(e).StartsWith("video/")) ??
                        resources.FirstOrDefault(e=>(Mime(e) is "*" or "application/octet-stream") && !Caption(e));
                    if(res==null)continue;
                    var captions=node.Elements().Where(e=>e.Name.LocalName is "CaptionInfo" or "CaptionInfoEx" ||
                        (resources.Contains(e) && Caption(e)))
                        .Select(e=>Uri.TryCreate(baseUri,e.Value,out var u) && u.Scheme is "http" or "https"?u:null)
                        .OfType<Uri>().Distinct().Select(u=>new SourceCaption(Uri.UnescapeDataString(u.Segments.Last()),u.AbsoluteUri)).ToArray();
                    items.Add(new(name,Http(baseUri,res.Value).AbsoluteUri,false,
                        long.TryParse((string?)res.Attribute("size"),out long bytes)?bytes:null,modified,parent.Service,id,
                        captions.Length>0?captions:null,parent.Endpoint));
                }
            }
            if(metadata)break;
            if(!int.TryParse(Field(result,"NumberReturned"),out int n)||n<=0||seen.Count==before)break;
            offset+=n;if(int.TryParse(Field(result,"TotalMatches"),out int total)&&total>0&&offset>=total)break;
        }
        return items;
    }
}
