using System.Drawing;
using System.Windows.Forms;

namespace ParallaxPlayer;

internal sealed partial class DesktopWindow
{
    readonly ListView files = Listing("파일 탐색기"), queue = Listing("현재 대기열");
    readonly TextBox pathBox = new() { Dock=DockStyle.Fill, AccessibleName="폴더 경로" };
    readonly ComboBox sort = new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=120, AccessibleName="폴더 정렬" };
    readonly ComboBox playlistName = new() { Width=133, AccessibleName="재생목록 이름", MaxLength=100 };
    readonly LibraryDurations fileDurations = new();
    static readonly FolderSortKey[] fileColumns = [FolderSortKey.Name, FolderSortKey.Modified, FolderSortKey.Size, FolderSortKey.Duration];
    LibrarySnapshot? lastFolder;
    IReadOnlyList<PlaylistEntry>? lastQueue;
    IReadOnlyList<string>? lastSaved;
    Guid? lastPlaying;
    readonly System.Windows.Forms.Timer selectionTimer = new() { Interval=60 };
    readonly Stack<string> previousFolders = new();
    string? goingBack;

    static ListView Listing(string name) => new DesktopMediaList { View=View.Details, Dock=DockStyle.Fill, FullRowSelect=true,
        MultiSelect=true, HideSelection=false, ShowItemToolTips=true, AccessibleName=name, HeaderStyle=ColumnHeaderStyle.Clickable };
    static TableLayoutPanel ListPage()
    {
        var grid = Grid();
        grid.Padding=new(18,14,16,10);
        grid.ColumnStyles.Add(new(SizeType.Percent,100));
        return grid;
    }

    Control MakeBrowser()
    {
        var grid=ListPage();
        grid.RowStyles.Add(new(SizeType.Absolute,47));
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent,100)); grid.RowStyles.Add(new(SizeType.Absolute,42)); grid.RowStyles.Add(new(SizeType.AutoSize));
        folderHeading.Font=new(Font.FontFamily,17,FontStyle.Bold);
        folderHeading.Text="내 PC";
        DesktopTheme.Field(pathBox);
        pathBox.Font = Font;
        DesktopTheme.Field(sort);
        var address = Grid();
        address.AutoSize=true; address.ColumnStyles.Add(new(SizeType.Percent,100)); address.ColumnStyles.Add(new(SizeType.AutoSize));
        pathBox.Anchor=AnchorStyles.Left | AnchorStyles.Right;
        address.Controls.Add(pathBox,0,0); address.Controls.Add(IconAction("\uE72A","경로로 이동",()=>Navigate(pathBox.Text)),1,0);
        pathBox.KeyDown += (_,e)=> { if(e.KeyCode==Keys.Enter) { e.SuppressKeyPress=true; Navigate(pathBox.Text); } };
        var options = Row();
        options.Margin=new(0,1,0,11);
        options.Controls.Add(IconAction("\uE72B","뒤로",Back));
        options.Controls.Add(IconAction("\uE74A","상위 폴더",()=>Perform(()=>host.Run(s=>s.Library.GoUpAsync()))));
        options.Controls.Add(IconAction("\uE72C","새로 고침 (F5)",RefreshFolder));
        sort.Margin = new(9,8,3,3);
        foreach (var key in fileColumns)
            foreach (bool descending in new[] { false, true })
                sort.Items.Add(new FolderSort(key, descending).Header(key));
        sort.SelectionChangeCommitted += (_,_)=>SetSort(sort.SelectedIndex);
        options.Controls.Add(sort);
        int[] widths = [220, 145, 78, 99];
        for (int i = 0; i < fileColumns.Length; i++)
            files.Columns.Add(FolderSort.Label(fileColumns[i]), widths[i]);
        files.Resize += (_,_)=>FitFileColumns();
        files.ColumnClick += (_,e)=>Perform(()=>host.Run(s=>s.Library.ToggleSortAsync(fileColumns[e.Column])));
        files.ItemActivate += (_,_)=>ActivateFile();
        files.ItemSelectionChanged += (_,_)=> { if(!synch) { selectionTimer.Stop(); selectionTimer.Start(); } };
        selectionTimer.Tick += (_,_)=>{
            selectionTimer.Stop();
            var selected = SelectedFiles().Select(x=>x.Path).ToArray();
            string? focus = (files.FocusedItem?.Tag as LibraryEntry)?.Path;
            string folder = lastFolder?.Folder ?? "";
            Perform(()=>host.Run(s=> { if(s.Library.Snapshot.Folder==folder) s.Library.SetSelection(selected,focus); }));
        };
        files.KeyDown += (_,e)=>{
            if(e.KeyCode==Keys.Delete) { e.Handled=true; Recycle(); }
            if(e.Control && e.KeyCode==Keys.A) { e.Handled=true; foreach(ListViewItem i in files.Items) i.Selected=true; }
            if(e.KeyCode==Keys.Back) { e.Handled=true; Perform(()=>host.Run(s=>s.Library.GoUpAsync())); }
        };
        files.ItemDrag += (_,_)=>{
            var paths=SelectedFiles().Select(e=>e.Path).ToArray();
            if(paths.Length>0) { var data=new DataObject(); data.SetData(DataFormats.FileDrop,paths); files.DoDragDrop(data,DragDropEffects.Copy); }
        };
        var actions=Row();
        actions.Controls.Add(Btn("선택 항목 열기",ActivateFile)); actions.Controls.Add(Btn("대기열에 추가",AddSelected));
        actions.Controls.Add(IconAction("\uE74D","휴지통으로 이동 (Delete)",Recycle));
        grid.Controls.Add(folderHeading,0,0); grid.Controls.Add(address,0,1); grid.Controls.Add(options,0,2);
        grid.Controls.Add(files,0,3); grid.Controls.Add(selectionDetail,0,4); grid.Controls.Add(actions,0,5);
        return grid;
    }
    LibraryEntry[] SelectedFiles() => files.SelectedItems.Cast<ListViewItem>().Select(i=>(LibraryEntry)i.Tag!).ToArray();
    void RefreshFolder()=>Perform(()=>host.Run(s=>s.Library.RefreshAsync()));
    void Back()
    {
        if(!previousFolders.TryPop(out var path)) return;
        goingBack=path;
        Navigate(path);
    }
    void SetSort(int index)=>Perform(()=>host.Run(s=>s.Library.SetSortAsync(new(fileColumns[index/2],(index&1)!=0))));
    void Navigate(string path)
    {
        path=path.Trim().Trim('"');
        Perform(()=>host.Run(s=>s.Library.NavigateAsync(path)));
    }
    void ActivateFile()
    {
        var selected=SelectedFiles();
        if(selected.Length==0) return;
        if(selected.Length==1 && selected[0].IsDirectory) Navigate(selected[0].Path);
        else OpenFiles(selected.Where(e=>!e.IsDirectory).Select(e=>e.Path).ToArray(),false);
    }
    void AddSelected()=>OpenFiles(SelectedFiles().Select(e=>e.Path).ToArray(),true);
    void OpenFiles(string[] paths,bool addOnly)
    {
        if(paths.Length==0) return;
        if (addOnly)
        {
            Perform(() => host.Run(async s => {
                if (await s.Library.AppendSelectionAsync(paths) == 0)
                    throw new IOException("추가할 영상이 없습니다.");
            }), "추가할 영상 확인 중…", "재생 대기열에 추가했습니다.");
            return;
        }
        Perform(()=>host.Run(s=>{
            if (paths.Length==1) { s.Execute("open",paths[0]); return; }
            var lists=s.Library.Playlists;
            int first=lists.Current.Count;
            lists.Add(paths);
            if(!s.PlayQueue(lists.Current[first].Id)) throw new IOException("재생할 파일이 없습니다.");
        }));
    }
    void ChooseFiles(bool addOnly)
    {
        using var dialog = new OpenFileDialog { Title=addOnly?"대기열에 추가":"영상 열기", Multiselect=true,
            Filter="영상 파일|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.m4v;*.wmv;*.ts;*.m2ts;*.mpg;*.mpeg;*.flv;*.ogv|모든 파일|*.*",
            InitialDirectory=current?.Library.Folder??"", RestoreDirectory=true };
        if(dialog.ShowDialog(this)!=DialogResult.OK) return;
        Navigate(Path.GetDirectoryName(dialog.FileNames[0])!);
        OpenFiles(dialog.FileNames,addOnly);
    }
    void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog { InitialDirectory=current?.Library.Folder??"", ShowNewFolderButton=false };
        if(dialog.ShowDialog(this)==DialogResult.OK) Navigate(dialog.SelectedPath);
    }

    async void Recycle()
    {
        var selected=SelectedFiles();
        if(selected.Length==0 || lastFolder?.Folder is not { Length:>0 } folder) return;
        MediaLibrary.RecycleConfirmation? ticket=null;
        var paths=selected.Select(e=>e.Path).ToArray();
        bool pendingSelection=selectionTimer.Enabled;
        selectionTimer.Stop();
        try
        {
            await host.Run(s=>{
                if(s.Library.Snapshot.Folder!=folder) return;
                if(pendingSelection) s.Library.SetSelection(paths);
                ticket=s.Library.PrepareRecycle(paths);
            });
        }
        catch(Exception ex) { notice=ex.Message; return; }
        if(ticket==null) { notice="선택한 항목이 바뀌었습니다. 목록에서 다시 선택하세요."; return; }
        var entries=ticket.Entries;
        string sample=string.Join(Environment.NewLine, entries.Take(5).Select(x=>(x.IsDirectory?"[폴더] ":"")+x.Name));
        if(entries.Count>5) sample += $"\n외 {entries.Count-5}개";
        if(MessageBox.Show(this,$"선택한 {entries.Count}개 항목을 휴지통으로 이동할까요? 폴더 안의 파일도 함께 이동합니다.\n\n{sample}",
            "휴지통으로 이동",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        Perform(()=>host.Run(async s=>{
            var results = await s.Library.RecycleAsync(ticket).ConfigureAwait(false);
            host.ReportRecycle(results);
            var errors = results.Where(r=>r.Status is RecycleStatus.Failed or RecycleStatus.Cancelled).ToArray();
            if(errors.Length>0) throw new IOException(string.Join(" · ",errors.Select(r=>Path.GetFileName(r.Path)+" "+r.Error)));
        }),"휴지통으로 이동 중…",$"{paths.Length}개 항목을 휴지통으로 이동했습니다.");
    }

    void RefreshBrowser(LibrarySnapshot folder)
    {
        if(ReferenceEquals(lastFolder,folder)) { UpdateVisibleDurations(); return; }
        bool folderChanged = folder.Folder != lastFolder?.Folder;
        if(folderChanged && lastFolder != null)
        {
            if(goingBack!=folder.Folder) previousFolders.Push(lastFolder.Folder);
            goingBack=null;
        }
        bool entriesChanged = !ReferenceEquals(folder.Entries,lastFolder?.Entries);
        lastFolder=folder;
        folderHeading.Text=folder.Folder==""?"내 PC":new DirectoryInfo(folder.Folder).Name;
        selectionDetail.Text=folder.SelectedPaths.Count switch {
            0 => folder.Loading?"불러오는 중…":$"항목 {folder.Entries.Count}개",
            1 => Path.GetFileName(folder.SelectedPaths[0]),
            _ => $"{folder.SelectedPaths.Count}개 선택  ·  {Path.GetFileName(folder.SelectedPaths[0])}"
        };
        if((folderChanged || !pathBox.Focused) && pathBox.Text!=folder.Folder)
        {
            pathBox.Text=folder.Folder;
            pathBox.SelectionStart=pathBox.TextLength;
            pathBox.ScrollToCaret();
        }
        sort.SelectedIndex=Array.IndexOf(fileColumns,folder.Sort.Key)*2+(folder.Sort.Descending?1:0);
        for (int i = 0; i < fileColumns.Length; i++)
        {
            string label = folder.Sort.Header(fileColumns[i]);
            if (files.Columns[i].Text != label) files.Columns[i].Text = label;
        }
        files.BeginUpdate();
        try
        {
            if(entriesChanged)
            {
                files.Items.Clear();
                foreach(var e in folder.Entries)
                {
                    var item=new ListViewItem(e.Name) { Tag=e, ToolTipText=e.Path };
                    item.SubItems.Add(e.ModifiedUtc==default?"":e.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                    item.SubItems.Add(LibraryDurations.FormatSize(e.SizeBytes));
                    item.SubItems.Add(e.IsDirectory ? "—" : "…");
                    files.Items.Add(item);
                }
            }
            if (!selectionTimer.Enabled || entriesChanged)
            {
                var selected=folder.SelectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach(ListViewItem i in files.Items)
                {
                    var entry=(LibraryEntry)i.Tag!;
                    i.Selected=selected.Contains(entry.Path);
                    if(entry.Path==folder.FocusedPath && entriesChanged) { i.Focused=true; i.EnsureVisible(); }
                }
            }
        }
        finally { files.EndUpdate(); }
        if (entriesChanged) FitFileColumns();
        UpdateVisibleDurations();
    }

    void UpdateVisibleDurations()
    {
        if (!files.Visible || files.Items.Count == 0 || files.TopItem is not { } top) return;
        int rows = files.ClientSize.Height / Math.Max(1, top.Bounds.Height) + 2;
        int end = Math.Min(files.Items.Count, top.Index + rows);
        for (int i = top.Index; i < end; i++)
        {
            var item = files.Items[i];
            if (item.SubItems[3].Text != "…") continue;
            string duration = fileDurations.Find((LibraryEntry)item.Tag!);
            if (duration != "…") item.SubItems[3].Text = duration;
        }
    }

    PlaylistEntry[] SelectedQueue()=>queue.SelectedItems.Cast<ListViewItem>().Select(i=>(PlaylistEntry)i.Tag!).ToArray();
    Control MakeQueue()
    {
        var grid=ListPage();
        grid.Padding=new(0,9,0,0);
        grid.RowStyles.Add(new(SizeType.Absolute,38));
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent,100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        queueHeading.Font=new(Font.FontFamily,13,FontStyle.Bold);
        queueHeading.Text="재생 대기열";
        playlistName.Text=""; playlistName.DropDownStyle=ComboBoxStyle.DropDown;
        DesktopTheme.Field(playlistName);
        DesktopTheme.Prompt(playlistName,"재생목록 이름");
        playlistName.Margin=new(3,8,3,3);
        playlistName.AccessibleDescription="저장할 이름을 입력하거나 목록에서 고르세요.";
        var saved=Row();
        saved.Controls.Add(new Label { Text="저장한 목록", AutoSize=true, ForeColor=DesktopTheme.Muted, Margin=new(3,9,7,0) });
        saved.Controls.Add(playlistName);
        saved.Controls.Add(IconAction("\uE765","재생목록 이름 화면 키보드",() =>
        {
            using var keyboard = new DesktopPlaylistKeyboard(playlistName.Text,playlistName.MaxLength);
            if (keyboard.ShowDialog(this) == DialogResult.OK)
                playlistName.Text = keyboard.PlaylistName;
            playlistName.Focus();
        }));
        saved.Controls.Add(IconAction("\uE74E","재생목록 저장",()=>PersistQueue(true)));
        saved.Controls.Add(IconAction("\uE777","저장한 재생목록 불러오기",()=>PersistQueue(false)));
        queue.Columns.Add("재생 순서",62); queue.Columns.Add("파일 이름",235);
        queue.Resize+=(_,_)=>FitQueueColumns();
        queue.ItemActivate+=(_,_)=>PlaySelected();
        queue.AllowDrop=true;
        queue.ItemDrag+=(_,e)=>{
            if(e.Item is ListViewItem { Tag: PlaylistEntry entry })
                queue.DoDragDrop(new DataObject("ParallaxQueueId",entry.Id.ToString()),DragDropEffects.Move);
        };
        queue.DragOver+=(_,e)=>e.Effect=e.Data?.GetDataPresent("ParallaxQueueId")==true?DragDropEffects.Move:
            e.Data?.GetDataPresent(DataFormats.FileDrop)==true?DragDropEffects.Copy:DragDropEffects.None;
        queue.DragEnter+=(_,e)=>e.Effect=e.AllowedEffect & (DragDropEffects.Copy|DragDropEffects.Move);
        queue.DragDrop+=(_,e)=>{
            var point=queue.PointToClient(new(e.X,e.Y));
            int index=queue.GetItemAt(point.X,point.Y)?.Index??Math.Max(0,queue.Items.Count-1);
            if(e.Data?.GetData("ParallaxQueueId") is string value && Guid.TryParse(value,out var id))
                Perform(()=>host.Run(s=>{ s.Library.Playlists.Move(id,index); }));
            else if(e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
                OpenFiles(paths,true);
        };
        queue.KeyDown+=(_,e)=>{ if(e.KeyCode==Keys.Delete) { e.Handled=true; RemoveQueue(); } };
        var actions=Row();
        actions.Controls.Add(IconAction("\uE710","대기열에 파일 추가",()=>ChooseFiles(true)));
        actions.Controls.Add(IconAction("\uE768","선택한 대기열 항목 재생",PlaySelected));
        actions.Controls.Add(IconAction("\uE892","이전 대기열 항목 재생",()=>StepQueue(-1)));
        actions.Controls.Add(IconAction("\uE893","다음 대기열 항목 재생",()=>StepQueue(1)));
        actions.Controls.Add(IconAction("\uE74A","항목을 위로 이동",()=>MoveQueue(-1)));
        actions.Controls.Add(IconAction("\uE74B","항목을 아래로 이동",()=>MoveQueue(1)));
        actions.Controls.Add(IconAction("\uE711","대기열에서 제거 (Delete)",RemoveQueue));
        grid.Controls.Add(queueHeading,0,0); grid.Controls.Add(saved,0,1); grid.Controls.Add(queue,0,2); grid.Controls.Add(actions,0,3);
        return grid;
    }
    void PersistQueue(bool save)
    {
        var name=playlistName.Text.Trim();
        if(name.Length==0) { notice="재생목록 이름을 입력하거나 선택하세요."; playlistName.Focus(); return; }
        if(save && current?.Saved.Contains(name,StringComparer.OrdinalIgnoreCase)==true &&
            MessageBox.Show(this,$"‘{name}’ 재생목록을 현재 대기열로 바꿀까요?","재생목록 저장",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        Perform(()=>host.Run(async s=>{
            if(save) await s.Library.Playlists.SaveAsAsync(name).ConfigureAwait(false);
            else if(!await s.Library.Playlists.LoadAsync(name).ConfigureAwait(false)) throw new IOException("저장한 재생목록을 찾지 못했습니다.");
        }),save?"저장 중…":"불러오는 중…",save?"재생목록을 저장했습니다.":"재생목록을 불러왔습니다.");
    }
    void PlaySelected()
    {
        var id=SelectedQueue().FirstOrDefault()?.Id;
        Perform(()=>host.Run(s=>{ if(!s.PlayQueue(id)) throw new IOException("재생할 파일이 없습니다."); }));
    }
    void StepQueue(int step)=>Perform(()=>host.Run(s=>{
        if(!(step>0?s.PlayNext():s.PlayPrevious())) throw new IOException(step>0?"마지막 항목입니다.":"첫 항목입니다.");
    }));
    void MoveQueue(int delta)
    {
        var selected=SelectedQueue();
        if(selected.Length!=1) { notice="옮길 항목 하나를 선택하세요."; return; }
        int to=queue.SelectedIndices[0]+delta;
        Perform(()=>host.Run(s=>{ s.Library.Playlists.Move(selected[0].Id,to); }));
    }
    void RemoveQueue()
    {
        var ids=SelectedQueue().Select(e=>e.Id).ToArray();
        Perform(()=>host.Run(s=>s.Library.Playlists.Remove(ids)));
    }
    void RefreshQueue(DesktopState s)
    {
        if(!ReferenceEquals(lastQueue,s.Queue) || lastPlaying!=s.Playing)
        {
            queueHeading.Text=$"재생 대기열  ·  {s.Queue.Count}";
            var selected=SelectedQueue().Select(e=>e.Id).ToHashSet();
            queue.BeginUpdate();
            queue.Items.Clear();
            for(int i=0;i<s.Queue.Count;i++)
            {
                var e=s.Queue[i];
                bool playing = s.Playing==e.Id;
                var row=new ListViewItem((playing?"▶  ":"")+(i+1).ToString("00")) { Tag=e,ToolTipText=e.Path,
                    BackColor=playing ? DesktopTheme.Active : DesktopTheme.Base,
                    ForeColor=playing ? DesktopTheme.AccentLight : DesktopTheme.Text };
                row.SubItems.Add(Path.GetFileName(e.Path)); queue.Items.Add(row); row.Selected=selected.Contains(e.Id);
            }
            queue.EndUpdate(); lastQueue=s.Queue; lastPlaying=s.Playing;
            FitQueueColumns();
        }
        if(!ReferenceEquals(lastSaved,s.Saved) && !playlistName.DroppedDown)
        {
            var name=playlistName.Text;
            playlistName.Items.Clear(); playlistName.Items.AddRange(s.Saved.Cast<object>().ToArray());
            playlistName.Text=name; lastSaved=s.Saved;
        }
    }
}
