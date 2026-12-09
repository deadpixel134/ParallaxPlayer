using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Forms = System.Windows.Forms;

namespace ParallaxPlayer;

internal sealed partial class DesktopWindow
{
    readonly Label folderHeading=new() { Dock=DockStyle.Fill, AutoEllipsis=true, TextAlign=ContentAlignment.MiddleLeft };
    readonly Label selectionDetail=new() { Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true, ForeColor=DesktopTheme.Muted };
    readonly LinkLabel playingFolder=new() { Dock=DockStyle.Fill, AutoSize=true, LinkBehavior=LinkBehavior.HoverUnderline,
        LinkColor=DesktopTheme.Muted, ActiveLinkColor=DesktopTheme.AccentLight, VisitedLinkColor=DesktopTheme.Muted, Padding=new(0,0,0,3), UseMnemonic=false };
    readonly ToolTip detailsTip=new();
    string? displayedFile;
    int titleWidth;
    readonly Label queueHeading=new() { Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft };
    readonly FlowLayoutPanel places=new() { Dock=DockStyle.Left, FlowDirection=FlowDirection.TopDown, WrapContents=false,
        AutoScroll=true, Padding=new(12,12,4,8), BackColor=DesktopTheme.Rail, Width=166 };
    readonly FlowLayoutPanel favorites=new() { AutoSize=true, FlowDirection=FlowDirection.TopDown, WrapContents=false };
    readonly ToolStripDropDownButton breadcrumbs=new("이동") { ToolTipText="상위 경로 및 위치" };
    IReadOnlyList<string>? lastFavorites;
    string placementFile="";
    string? initialFolder;
    sealed record Placement(int X,int Y,int W,int H,bool Maximized,string Folder);
    void ConfigurePlacement(string profile)
    {
        placementFile=Path.Combine(profile,"pc-window.json");
        StartPosition=FormStartPosition.WindowsDefaultLocation;
        Load+=(_,_)=>{
            var work=Screen.FromControl(this).WorkingArea;
            int w = Math.Min(work.Width, LogicalToDeviceUnits(1380)), h = Math.Min(work.Height, LogicalToDeviceUnits(900));
            var bounds=new Rectangle(work.X+(work.Width-w)/2,work.Y+(work.Height-h)/2,w,h);
            try
            {
                if(File.Exists(placementFile) && JsonSerializer.Deserialize<Placement>(File.ReadAllText(placementFile)) is {} p)
                {
                    var saved=new Rectangle(p.X,p.Y,p.W,p.H);
                    var area=Screen.FromRectangle(saved).WorkingArea;
                    int width=Math.Clamp(saved.Width,Math.Min(MinimumSize.Width,area.Width),area.Width);
                    int height=Math.Clamp(saved.Height,Math.Min(MinimumSize.Height,area.Height),area.Height);
                    bounds=new Rectangle(Math.Clamp(saved.X,area.Left,area.Right-width),
                        Math.Clamp(saved.Y,area.Top,area.Bottom-height),width,height);
                    initialFolder=p.Folder;
                    if(p.Maximized) WindowState=FormWindowState.Maximized;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { notice=ex.Message; }
            Bounds=bounds;
            SizeColumnsAndPlaces();
            UpdateRail();
        };
    }
    void SavePlacement()
    {
        Rectangle r=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(placementFile)!);
            var data=new Placement(r.X,r.Y,r.Width,r.Height,WindowState==FormWindowState.Maximized,lastFolder?.Folder??"");
            string tmp=placementFile+"."+Guid.NewGuid()+".tmp";
            File.WriteAllText(tmp,JsonSerializer.Serialize(data)); File.Move(tmp,placementFile,true);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(e); }
    }
    void UpdateRail() => places.Visible = ClientSize.Width>=LogicalToDeviceUnits(1060);
    void SizeColumnsAndPlaces()
    {
        listSpacing.ImageSize=new Size(1,Math.Clamp(LogicalToDeviceUnits(42),20,256));
        files.SmallImageList=listSpacing;
        queue.SmallImageList=listSpacing;
        places.Width=LogicalToDeviceUnits(166);
        foreach(var b in places.Controls.OfType<Button>().Concat(favorites.Controls.OfType<Button>()))
            b.Size=new(LogicalToDeviceUnits(138),LogicalToDeviceUnits(34));
        files.Columns[1].Width=TextRenderer.MeasureText("2000-12-31 23:59",files.Font).Width+LogicalToDeviceUnits(23);
        queue.Columns[0].Width=TextRenderer.MeasureText(queue.Columns[0].Text,queue.Font).Width+LogicalToDeviceUnits(24);
        FitFileColumns();
        FitQueueColumns();
    }
    Button Place(string name,Action action)
    {
        var b=Btn(name,action);
        b.AutoSize=false; b.Size=new(LogicalToDeviceUnits(138),LogicalToDeviceUnits(34)); b.TextAlign=ContentAlignment.MiddleLeft;
        b.AutoEllipsis=true; b.BackColor=DesktopTheme.Rail;
        return b;
    }
    Label Heading(string name,int size)
    {
        return new Label { Text=name, AutoSize=true, ForeColor=DesktopTheme.Muted,
            Font=new(Font.FontFamily,size,FontStyle.Bold), Margin=new(7,12,0,8) };
    }
    void MakePlaces()
    {
        places.Controls.Add(Heading("위치",11));
        (string Name, Action Open)[] locations=[
            ("내 PC",()=>Navigate("")),
            ("동영상",()=>Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos))),
            ("문서",()=>Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))),
            ("재생 파일 위치",()=>{ if(current?.File is { Length:>0 } f) Navigate(Path.GetDirectoryName(f)!); })
        ];
        foreach(var location in locations) places.Controls.Add(Place(location.Name,location.Open));
        places.Controls.Add(Heading("즐겨찾기",11));
        void ToggleFavorite()
        {
            if(lastFolder?.Folder is { Length:>0 } path) Perform(()=>host.Run(s=>s.History.ToggleFavoriteFolder(path)));
        }
        places.Controls.Add(Place("즐겨찾기 전환",ToggleFavorite));
        places.Controls.Add(favorites);
        breadcrumbs.DropDownOpening+=(_,_)=>{
            breadcrumbs.DropDownItems.Clear();
            string? path=lastFolder?.Folder;
            while(!string.IsNullOrEmpty(path))
            {
                string destination=path;
                breadcrumbs.DropDownItems.Add(path,null,(_,_)=>Navigate(destination));
                path=Path.GetDirectoryName(path);
            }
            if(breadcrumbs.DropDownItems.Count>0) breadcrumbs.DropDownItems.Add(new ToolStripSeparator());
            foreach(var location in locations) breadcrumbs.DropDownItems.Add(location.Name,null,(_,_)=>location.Open());
            breadcrumbs.DropDownItems.Add(new ToolStripSeparator());
            breadcrumbs.DropDownItems.Add("즐겨찾기 전환",null,(_,_)=>ToggleFavorite());
            foreach(var favorite in lastFavorites ?? [])
                breadcrumbs.DropDownItems.Add(new DirectoryInfo(favorite).Name,null,(_,_)=>Navigate(favorite));
        };
    }
    void RefreshPlaces(IReadOnlyList<string> paths)
    {
        if(ReferenceEquals(lastFavorites,paths)) return;
        lastFavorites=paths;
        while(favorites.Controls.Count>0) favorites.Controls[0].Dispose();
        foreach(var p in paths) favorites.Controls.Add(Place(new DirectoryInfo(p).Name,()=>Navigate(p)));
    }
    internal static string ShortName(string name, int width, Font font)
    {
        if(TextRenderer.MeasureText(name,font).Width<=width) return name;
        // Keep the distinguishing episode number and extension visible in narrow columns.
        int left=name.Length/2, right=name.Length-left-1;
        while(left>0 && right>0)
        {
            string text=name[..left]+"…"+name[^right..];
            if(TextRenderer.MeasureText(text,font).Width<=width) return text;
            if(left>=right-3) left--; else right--;
        }
        return name;
    }
    void FitFileColumns()
    {
        if(files.Columns.Count != fileColumns.Length) return;
        int metadataWidth = files.Columns[1].Width + files.Columns[2].Width + files.Columns[3].Width;
        files.Columns[0].Width = Math.Max(LogicalToDeviceUnits(175), files.ClientSize.Width - metadataWidth);
    }
    void FitQueueColumns() => queue.Columns[1].Width=Math.Max(120,queue.ClientSize.Width-queue.Columns[0].Width);
    void ShowPlayingFile(string file)
    {
        if(displayedFile==file && titleWidth==title.ClientSize.Width) return;
        displayedFile=file;
        titleWidth=title.ClientSize.Width;
        title.Text=file.Length==0?"재생할 영상 선택":ShortName(Path.GetFileName(file),Math.Max(80,titleWidth),title.Font);
        string? directory=Path.GetDirectoryName(file);
        playingFolder.Text=string.IsNullOrEmpty(directory)?"":"재생 폴더  ·  "+new DirectoryInfo(directory).Name;
        detailsTip.SetToolTip(playingFolder,directory); detailsTip.SetToolTip(title,file);
    }
}
