using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Forms = System.Windows.Forms;

namespace ParallaxPlayer;

internal sealed partial class DesktopWindow : Form
{
    readonly DesktopHost host;
    readonly ToolStrip toolbar = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new(18,9,18,9), TabStop = true };
    readonly DesktopToggle previewToggle = new() { Text = "PC 미리보기", Checked = true, Size = new(135, 32),
        AccessibleName = "PC 미리보기", BackColor=DesktopTheme.Rail, ForeColor=DesktopTheme.Text };
    readonly ToolStripButton retryVr = new("VR 다시 연결") { Visible = false };
    readonly ToolStripSplitButton settings = new("영상 설정");
    DesktopVideoSettings? videoSettings;
    readonly ImageList listSpacing = new();
    readonly Forms.Panel stage = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(13,13,13), Margin = new(0,12,0,0) };
    readonly Forms.Panel screen = new() { BackColor = Color.Black, AccessibleName = "한쪽 눈 미리보기" };
    readonly Label title = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, BackColor=DesktopTheme.Base,
        ForeColor=DesktopTheme.Text, Margin=Padding.Empty, Text="재생할 영상 선택" };
    readonly Label time = new() { AutoSize = true, Anchor = AnchorStyles.Right, ForeColor = DesktopTheme.Muted,
        BackColor = DesktopTheme.Base, Text = "0:00 / 0:00" };
    readonly Label status = new() { Dock = DockStyle.Bottom, Height = 32, Padding = new(20,0,12,0), AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, ForeColor = DesktopTheme.Muted, BackColor = DesktopTheme.Rail };
    readonly RowStyle previewRow=new(SizeType.Percent,56);
    readonly DesktopTimeline timeline = new() { Dock = DockStyle.Fill };
    readonly DesktopPlayButton play = new() { Size = new(53,36), Text = "\uE768", AccessibleName = "재생", Enabled = false };
    readonly TrackBar volume = new() { Minimum=0, Maximum=100, TickStyle=TickStyle.None, Width=108, Height=32,
        AutoSize=false, AccessibleName="음량", SmallChange=5, LargeChange=10 };
    readonly DesktopToggle mute = new() { Size = new(109,36), Text = "음소거", AccessibleName = "음소거", AutoCheck = false,
        BackColor=DesktopTheme.Base, ForeColor=DesktopTheme.Text };
    readonly Icon? appIcon;
    readonly NotifyIcon tray = new() { Icon=SystemIcons.Application, Text="Parallax Player · PC 창 열기" };
    readonly Forms.Timer timer = new() { Interval=125 };
    DesktopState? current;
    bool closing, synch, volumeDrag;
    string notice = "";
    long noticeVersion;


    internal DesktopWindow(DesktopHost host,string profile)
    {
        this.host = host;
        Text = "Parallax Player · PC";
        if (Environment.ProcessPath is { } executable)
            appIcon = System.Drawing.Icon.ExtractAssociatedIcon(executable);
        tray.Icon = Icon = appIcon ?? SystemIcons.Application;
        Font = PlayerFonts.Create(10.5f);
        BackColor=DesktopTheme.Base;
        ForeColor=DesktopTheme.Text;
        DesktopTheme.EnableDarkCaption(this);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new(800,610);
        ClientSize = new(1280,790);
        toolbar.Font=Font;
        toolbar.ForeColor=DesktopTheme.Text;
        toolbar.Renderer=new DesktopTheme.StripRenderer();
        ConfigurePlacement(profile);
        MakePlaces();
        toolbar.Items.Add(new ToolStripLabel("PARALLAX") { Font = PlayerFonts.Create(14, FontStyle.Bold),
            ForeColor = DesktopTheme.Text, Margin = new(0,0,22,0) });
        StripAction("\uE8E5", "파일 열기 (Ctrl+O)", () => ChooseFiles(false));
        StripAction("\uE838", "폴더 열기", ChooseFolder);
        toolbar.Items.Add(breadcrumbs);
        toolbar.Items.Add(new ToolStripSeparator());
        toolbar.Items.Add(settings);
        settings.ButtonClick += (_,_) => OpenVideoSettings();
        settings.DropDownOpening += (_,_) => BuildSettings();
        var previewItem = new ToolStripControlHost(previewToggle) { Alignment = ToolStripItemAlignment.Right,
            AutoSize = false, Size = previewToggle.Size, AccessibleName = previewToggle.AccessibleName };
        toolbar.Items.Add(previewItem);
        void SizeTransport()
        {
            previewItem.Size = LogicalToDeviceUnits(new Size(135,32));
            mute.Size = LogicalToDeviceUnits(new Size(109,35));
            play.Size = LogicalToDeviceUnits(new Size(53,35));
            status.Height = LogicalToDeviceUnits(29);
        }
        Load += (_,_)=>SizeTransport();
        detailsTip.SetToolTip(previewToggle, "PC 영상 표시 / 숨기기");
        previewToggle.CheckedChanged += (_,_) => UpdatePreview();
        StripAction("\uE921", "알림 영역으로 숨기기", HideDesktop);
        toolbar.Items.Add(retryVr);
        retryVr.Click += (_,_) => Command("restart-vr");
        var split = new SplitContainer { Dock=DockStyle.Fill, Size=new(1100,720), SplitterWidth=7,
            BackColor=DesktopTheme.Rail, Panel1MinSize=340, Panel2MinSize=340, SplitterDistance=500 };
        split.Panel1.BackColor = split.Panel2.BackColor = DesktopTheme.Base;
        split.Panel1.Controls.Add(MakeBrowser());
        var right = Grid();
        right.RowStyles.Add(new(SizeType.Absolute,27));
        right.RowStyles.Add(new(SizeType.Absolute,46));
        right.RowStyles.Add(new(SizeType.AutoSize));
        right.RowStyles.Add(previewRow);
        right.RowStyles.Add(new(SizeType.Absolute,32));
        right.RowStyles.Add(new(SizeType.AutoSize));
        right.RowStyles.Add(new(SizeType.Percent,44));
        right.ColumnStyles.Add(new(SizeType.Percent,100));
        right.Padding = new(18,14,20,10);
        title.Font = new Font(Font.FontFamily, 17, FontStyle.Bold);
        title.UseMnemonic=false;
        playingFolder.LinkClicked+=(_,_)=>{ if(current?.File is {Length:>0} file) Navigate(Path.GetDirectoryName(file)!); };
        right.Controls.Add(new Label { Text = "현재 영상", Dock = DockStyle.Fill, ForeColor = DesktopTheme.Muted,
            TextAlign = ContentAlignment.MiddleLeft },0,0);
        right.Controls.Add(title,0,1); right.Controls.Add(playingFolder,0,2);
        right.Controls.Add(stage,0,3);
        var progress = Grid();
        progress.ColumnStyles.Add(new(SizeType.Percent,100));
        progress.ColumnStyles.Add(new(SizeType.AutoSize));
        progress.Controls.Add(timeline,0,0);
        progress.Controls.Add(time,1,0);
        right.Controls.Add(progress,0,4);
        stage.Controls.Add(screen);
        stage.Resize += (_,_) => SizeScreen();
        var transport = Row();
        transport.Controls.Add(IconAction("\uE892","이전 파일",()=>Command("previous-file")));
        transport.Controls.Add(Btn("−10초", () => Command("skip","-10")));
        play.Font = DesktopTheme.Icons(13);
        detailsTip.SetToolTip(play, "재생");
        play.Click += (_,_) => Command("toggle");
        transport.Controls.Add(play);
        transport.Controls.Add(Btn("+10초", () => Command("skip","10")));
        transport.Controls.Add(IconAction("\uE893","다음 파일",()=>Command("next-file")));
        mute.Click += (_,_) => Command("mute");
        detailsTip.SetToolTip(mute, "음소거 전환");
        transport.Controls.Add(mute); transport.Controls.Add(volume);
        right.Controls.Add(transport,0,5);
        right.Controls.Add(MakeQueue(),0,6);
        volume.MouseDown += (_,_) => volumeDrag=true;
        volume.MouseUp += (_,_) => volumeDrag=false;
        volume.Scroll += (_,_) => { if (!synch) Command("volume", volume.Value.ToString()); };
        timeline.PreviewChanged += UpdateClock;
        timeline.Seek += position => Command("seek", position.ToString("F3",CultureInfo.InvariantCulture));
        split.Panel2.Controls.Add(right);
        Controls.Add(split); Controls.Add(places); Controls.Add(status); Controls.Add(toolbar);
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("PC 창 열기",null,(_,_)=>RestoreDesktop());
        trayMenu.Items.Add("종료",null,(_,_)=>Close());
        tray.ContextMenuStrip=trayMenu;
        tray.DoubleClick += (_,_) => RestoreDesktop();
        tray.Click += (_,e) => { if (e is MouseEventArgs { Button: MouseButtons.Left }) RestoreDesktop(); };
        timer.Tick += (_,_) => RefreshState();
        Shown += (_,_) => {
            tray.Visible=true;
            SizeScreen(); UpdatePreview(); timer.Start();
            _ = host.Run(s => {
                if (s.Library.Snapshot.Entries.Count == 0 && !s.Library.Snapshot.Loading)
                    return s.Library.NavigateAsync(s.CurrentFile.Length > 0 ? Path.GetDirectoryName(s.CurrentFile)! :
                        initialFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
                return Task.CompletedTask;
            });
        };
        VisibleChanged += (_,_)=>UpdatePreview();
        Resize += (_,_)=>{ UpdateRail(); UpdatePreview(); };
        DpiChanged+=(_,_)=>BeginInvoke(() => { SizeColumnsAndPlaces(); SizeTransport(); });
    }

    void StripAction(string glyph, string name, Action action)
    {
        var item = new ToolStripButton(glyph) { Font = DesktopTheme.Icons(13), AccessibleName = name,
            ToolTipText = name, AutoSize = false, Size = new(37,32), DisplayStyle = ToolStripItemDisplayStyle.Text };
        item.Click += (_,_) => action();
        toolbar.Items.Add(item);
    }

    static TableLayoutPanel Grid() => new() { Dock=DockStyle.Fill, Margin=Padding.Empty, Padding=Padding.Empty };
    static FlowLayoutPanel Row() => new() { AutoSize=true, Dock=DockStyle.Fill, WrapContents=true, Margin=Padding.Empty };
    static Button Btn(string text, Action action)
    {
        var button = new Button { Text=text, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink,
            Padding=new(8,3,8,3), MinimumSize=new(0,35), AccessibleName=text };
        DesktopTheme.ButtonStyle(button);
        button.Click += (_,_) => action();
        return button;
    }

    Button IconAction(string glyph, string name, Action action)
    {
        var button = Btn(name, action);
        button.Text = glyph;
        button.Font = DesktopTheme.Icons(12);
        button.AutoSize = false;
        button.Size = new(36,35);
        void SizeIcon() => button.Size = LogicalToDeviceUnits(new Size(34,35));
        button.HandleCreated += (_,_)=>SizeIcon();
        button.DpiChangedAfterParent += (_,_)=>SizeIcon();
        button.Padding = Padding.Empty;
        detailsTip.SetToolTip(button, name);
        return button;
    }

    void SizeScreen()
    {
        int width = Math.Min(stage.ClientSize.Width, (int)(stage.ClientSize.Height*16d/9));
        int height = width*9/16;
        screen.SetBounds((stage.ClientSize.Width-width)/2,(stage.ClientSize.Height-height)/2,width,height);
    }
    void UpdatePreview()
    {
        bool show = Visible && WindowState != FormWindowState.Minimized && previewToggle.Checked;
        previewRow.Height = previewToggle.Checked ? 56 : 0;
        stage.Visible = previewToggle.Checked;
        screen.Visible = show;
        host.SetPreview(show ? screen.Handle : 0);
    }
    void HideDesktop()
    {
        Hide();
        tray.ShowBalloonTip(2000, "Parallax Player", "알림 영역의 Parallax Player 아이콘으로 PC 창을 다시 열 수 있습니다.",ToolTipIcon.Info);
    }
    internal void RestoreDesktop()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }
    internal void Finish() { closing=true; Close(); }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(closing) SavePlacement();
        if (!closing)
        {
            e.Cancel = true;
            _ = host.Run(s => StereoKit.SK.Quit());
        }
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { videoSettings?.Dispose(); listSpacing.Dispose(); detailsTip.Dispose(); selectionTimer.Dispose(); timer.Dispose(); tray.ContextMenuStrip?.Dispose(); tray.Dispose(); }
        base.Dispose(disposing);
        if (disposing) appIcon?.Dispose();
    }

    // Commands and snapshot publication run on the session thread. Await disk work on the UI thread.
    async void Perform(Func<Task> work, string pending="", string done="")
    {
        var version = ++noticeVersion;
        notice = pending;
        try { await work(); if (version == noticeVersion) notice=done; }
        catch (Exception ex) { if (version == noticeVersion) notice=ex.Message; }

    }
    void Command(string cmd, string arg="") => Perform(() => host.Run(s=>s.Execute(cmd,arg)));
    static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0,seconds)).ToString(seconds>=3600?@"h\:mm\:ss":@"m\:ss");
    void UpdateClock()
    {
        if(current != null) time.Text = $"{Clock(timeline.ShownPosition)} / {Clock(current.Player.Media.Duration)}";
    }
    void RefreshState()
    {
        if (!Visible || host.Snapshot is not {} state) return;
        current = state;
        synch = true;
        try
        {
            var media = state.Player.Media;
            videoSettings?.ShowState(state.Player);
            ShowPlayingFile(state.File);
            timeline.UpdateTime(media.Position,media.Duration);
            UpdateClock();
            bool playing = media.Loaded && !media.Paused && !media.Ended;
            string playbackAction = playing ? "일시정지" : "재생";
            if (play.AccessibleName != playbackAction)
            {
                play.Text = playing ? "\uE769" : "\uE768";
                play.AccessibleName = playbackAction;
                detailsTip.SetToolTip(play, playbackAction);
            }
            play.Enabled = media.Loaded;
            mute.Checked = media.Muted;
            if (!volumeDrag) volume.Value = Math.Clamp((int)media.Volume,0,100);
            retryVr.Visible = state.RetryVr;
            RefreshBrowser(state.Library);
            RefreshQueue(state);
            RefreshPlaces(state.Favorites);
            string progress = state.Library.Loading ? "폴더를 읽는 중…" :
                state.Library.ReadingDurations ? "영상 재생 시간을 읽는 중…" :
                state.Seeking ? "재생 위치를 옮기는 중…" :
                state.File.Length != 0 && (media.Path != state.File || media.Status == "Opening") ? "영상을 여는 중…" :
                state.Player.FormatStatus=="Inspecting" ? "영상 형식을 확인하는 중…" :
                media.Loaded ? $"{state.Player.Projection} · {state.Player.Layout} · {media.Speed:0.##}×" : "준비";
            status.Text = new[] { host.PreviewError, media.Error, state.Library.Error, state.PlaylistError,
                notice, progress }.FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x)) ?? "";
        }
        finally { synch = false; }
    }

    void BuildSettings()
    {
        settings.DropDownItems.Clear();
        if (current is not {} state) return;
        var p=state.Player;
        settings.DropDownItems.Add("영상 설정 열기",null,(_,_)=>OpenVideoSettings());
        void Choices(string label, string cmd, string selected, IEnumerable<(string Value,string Text)> values)
        {
            var menu=new ToolStripMenuItem(label);
            foreach (var (value,text) in values)
                menu.DropDownItems.Add(new ToolStripMenuItem(text, null, (_,_)=>Command(cmd,value)) { Checked=value==selected });
            settings.DropDownItems.Add(menu);
        }
        Choices("투영", "projection", p.Projection.ToString(), Enum.GetNames<Projection>().Select(x=>(x,x)));
        Choices("좌우 · 상하 배치", "layout", p.Layout.ToString(), Enum.GetNames<Packing>().Select(x=>(x,x)));
        settings.DropDownItems.Add(new ToolStripMenuItem("눈 바꾸기",null,(_,_)=>Command("swap")) { Checked=p.Swap });
        Choices("어안 렌즈 화각","fov",p.FisheyeFov.ToString("0"),new[]{"90","120","150","180","190","200","220","240"}.Select(x=>(x,x+"°")));
        Choices("재생 속도","speed",p.Media.Speed.ToString("0.##"),new[]{"0.25","0.5","0.75","1","1.25","1.5","2","3","4"}.Select(x=>(x,x+"×")));
        var audioTracks=p.Media.Tracks.Where(t=>t.Type=="audio" && t.Supported).Select(t=>(t.Id,t.Label)).ToArray();
        if(audioTracks.Length>0) Choices("오디오 트랙","audio",p.Media.Audio,audioTracks);
        Choices("자막 트랙","subtitle",p.Media.Subtitle,p.Media.Tracks.Where(t=>t.Type=="sub" && t.Supported)
            .Select(t=>(t.Id,t.Label)).Prepend(("no","끄기")));
        Choices("자막 거리","caption-distance",p.CaptionDistance.ToString("0.##"),new[]{"0.5","0.75","1","1.5","2","3"}.Select(x=>(x,x+" m")));
        settings.DropDownItems.Add(new ToolStripMenuItem("자동 시차 보정 (VR180)",null,(_,_)=>Command("comfort"))
            { Checked=p.ComfortPreferred });
        settings.DropDownItems.Add("정면 재설정",null,(_,_)=>Command("recenter"));
        if(p.Media.Status=="Error") settings.DropDownItems.Add("다시 열기",null,(_,_)=>Command("retry"));
    }
    void OpenVideoSettings()
    {
        if (videoSettings is { IsDisposed:false }) { videoSettings.Activate(); return; }
        if (current is null) return;
        videoSettings=new DesktopVideoSettings(Command, async () => {
            bool saved=false;
            await host.Run(async s=> { saved=await s.Library.ResetFolderSortsAsync().ConfigureAwait(false); });
            return saved;
        });
        videoSettings.FormClosed+=(_,_)=>videoSettings=null;
        videoSettings.ShowState(current.Player);
        videoSettings.Show(this);
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys == (Keys.Control|Keys.O)) { ChooseFiles(false); return true; }
        if (keys == (Keys.Control|Keys.L)) { pathBox.Focus(); pathBox.SelectAll(); return true; }
        if (keys == Keys.F5) { RefreshFolder(); return true; }
        if (keys == Keys.Space && !pathBox.Focused && !playlistName.Focused && ActiveControl is not ButtonBase &&
            !mute.Focused && !previewToggle.Focused &&
            !files.Focused && !queue.Focused && !sort.Focused) { Command("toggle"); return true; }
        return base.ProcessCmdKey(ref msg,keys);
    }
}
