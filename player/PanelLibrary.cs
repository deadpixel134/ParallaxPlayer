using static ParallaxPlayer.PanelTone;
using static ParallaxPlayer.PanelType;

namespace ParallaxPlayer;

internal sealed partial class Panel
{
    enum LibraryTab { Folder, Recent, Favorites }
    readonly LibraryThumbnails thumbnails = new();
    const int ListWidth = PanelSurface.LibraryWidth - 70;
    readonly Stack<string> folderBack = new();
    readonly Dictionary<string, int> folderOffsets = new(StringComparer.OrdinalIgnoreCase);
    LibraryTab libraryTab;
    int shortcutOffset;
    int jumpPage, jumpCount, jumpGroup;
    const int JumpGroupSize = 20;
    Action<int>? chooseLibraryPage;
    int visibleLibraryPage;
    IReadOnlyList<LibraryEntry> visibleLibraryRows = [];
    bool libraryStarted, revealSelection;
    string? lastFolder;
    string? revealPath;
    string? fullName;
    string detailHeading = "전체 이름";
    int detailPage;
    bool? browserFocusOverride;
    readonly LibraryDurations durations = new();
    string? focusedFile;
    string? initialFolder;
    string videosFolder = "";
    LibraryEntry? previewRow;
    string[] checkedLocations = [];
    Task<HashSet<string>>? missingTask;
#if ANDROID
    long nextRemoteCheck;
    HashSet<string>? lastMissing;
#endif

    void OpenBrowser(PlayerSession player, MediaState media, LibraryTab tab = LibraryTab.Folder)
    {
        var library = player.Library;
        browserFocusOverride = null;
        bool changed = !SamePath(browserSource, media.Path) && media.Path.Length > 0;
        if (!libraryStarted || changed)
        {
            string? folder;
            if (media.Path.Length > 0) folder = Path.GetDirectoryName(media.Path);
            else
            {
#if ANDROID
                videosFolder = HeadsetSources.Movies;
#else
                videosFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
#endif
#if DEBUG
                videosFolder = ProbeBrowser(videosFolder) ?? "";
#endif
                initialFolder = folder = player.History.LastBrowsedFolder ?? videosFolder;
            }
            _ = library.NavigateAsync(folder ?? "");
            revealPath = media.Path.Length > 0 ? media.Path : null;
            revealSelection = true;
        }
        else _ = library.RefreshAsync();
        libraryStarted = true;
        browserSource = media.Path;
        SetLibraryTab(tab);
        Go(Page.Files);
    }

    void SetLibraryTab(LibraryTab next)
    {
        libraryTab = next;
        shortcutOffset = scrollDirection = 0;
        focusedFile = null;
        previewRow = null;
        checkedLocations = [];
        surface.ResetFocus();
    }

    int ReadStickScroll(float y, double now)
    {
        float magnitude = MathF.Abs(y);
        int direction = -Math.Sign(y);
        if (magnitude < .32f)
        {
            scrollDirection = 0;
            return 0;
        }
        if (direction != scrollDirection)
        {
            if (magnitude < .52f) return 0;
            scrollDirection = direction;
            nextScrollAt = now + .35;
            return direction;
        }
        if (now < nextScrollAt) return 0;
        nextScrollAt = now + .24 - .16 * Math.Clamp((magnitude - .32f) / .68f, 0, 1);
        return direction;
    }

    void Files(PlayerSession player, MediaState media, bool focusBrowser, PanelInput input)
    {
        visibleLibraryRows = [];
        var library = player.Library;
        var listing = library.Snapshot;
        string location = listing.Folder;
        if (initialFolder is { } startingPath && (!SamePath(location, startingPath) || !listing.Loading))
        {
            initialFolder = null;
            if (SamePath(location, startingPath) && listing.Error is not null && startingPath.Length > 0)
            {
                initialFolder = SamePath(startingPath, videosFolder) ? "" : videosFolder;
                _ = library.NavigateAsync(initialFolder);
                listing = library.Snapshot;
                location = listing.Folder;
            }
        }
        if (libraryTab == LibraryTab.Folder && !listing.Loading && listing.Error is null)
            player.History.RememberFolder(location);
        if (!SamePath(lastFolder, location))
        {
            lastFolder = location;
            revealSelection = true;
            previewRow = null;
            surface.ResetFocus();
            surface.CancelDrag();
        }
        if (focusBrowser)
            surface.QueueAccess("queue-access",library.Playlists.Current.Count,() => browserFocusOverride=false);
        else
            QueueWings(player);
        bool gallery = libraryTab != LibraryTab.Folder || !library.DetailedView;
        int rowHeight = (PanelSurface.TableHeight - 316) / player.History.ListRows;
        int pageSize = gallery ? Math.Max(1, (surface.ContentHeight - 366) / 193) * 3
            : Math.Max(1, (surface.ContentHeight - 316) / rowHeight);
        int toolbarY = gallery ? 132 : 80;
        bool canSelect = libraryTab == LibraryTab.Folder && location.Length != 0 && !listing.Loading;
        var selected = listing.SelectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedEntries = canSelect && selected.Count > 0
            ? listing.Entries.Where(entry => selected.Contains(entry.Path)).ToArray() : [];
        var selectedPaths = appendWork == null ? selectedEntries.Select(entry => entry.Path).ToArray() : [];
        surface.AppendRail(selectedPaths.Length, () => AddToQueue(player, selectedPaths));
        string leaf = MediaLibrary.DisplayName(Path.TrimEndingDirectorySeparator(location));
        surface.Text(libraryTab == LibraryTab.Folder ? leaf.Length == 0
                ? location.Length == 0 ? StorageHome : location : leaf
            : libraryTab == LibraryTab.Recent ? "최근 영상" : "즐겨찾기", 35, 48, 805, Title);
#if ANDROID
        surface.Button("network", "네트워크", 900 + surface.WidthChange, 20, 180, 52, () => HeadsetSources.Show(path => { SetLibraryTab(LibraryTab.Folder); LoadFolder(library,path); }), type:Small);
#endif
        surface.Tool("library-home", Symbols.Home, "홈 · 드라이브 목록", 1124 + surface.WidthChange, 20, () => OpenDrives(library));
        surface.Tool("library-size",Symbols.Expand,focusBrowser ? "세 칸 보기" : "탐색기 확대",1192 + surface.WidthChange,20,
            () =>
            {
                player.History.SetExpandExplorer(!focusBrowser);
                browserFocusOverride = !focusBrowser;
            });
        surface.Tool("library-settings",Symbols.Settings,"탐색기 설정",1260 + surface.WidthChange,20,() => Go(Page.ExplorerSettings));
        surface.Tool("back",Symbols.Close,"탐색기 닫기",1327 + surface.WidthChange,20,() => Go(Page.Player));

        IReadOnlyList<LibraryEntry> entries;
        int first, rowStart;
        if (libraryTab == LibraryTab.Folder)
        {
            surface.Tool("file-view",gallery ? '\uEA37' : '\uE8A9',gallery ? "자세히 보기" : "큰 미리보기",929 + surface.WidthChange,toolbarY,
                () =>
                {
                    library.ToggleDetailedView();
                    browserFocusOverride = null;
                });
            surface.Tool("folder-back",Symbols.Back,"이전 폴더",32,toolbarY,folderBack.Count>0 ? () => PreviousFolder(library) : null);
            void GoToParent()
            {
                folderBack.Push(location);
                _ = library.GoUpAsync();
            }
            surface.Tool("parent",Symbols.Up,"상위 폴더",96,toolbarY,location.Length>0 ? GoToParent : null);
            surface.Tool("reload",Symbols.Refresh,"새로 고침",160,toolbarY,() =>
            {
                _ = library.RefreshAsync();
                surface.ResetFocus();
            });
            bool favorite=player.History.IsFavoriteFolder(location);
            surface.Tool("favorite",favorite ? Symbols.Starred : Symbols.Star,favorite ? "즐겨찾기 해제" : "즐겨찾기에 추가",224,toolbarY,
                location.Length==0 ? null : () => player.History.ToggleFavoriteFolder(location),favorite);
            bool newest = listing.Sort == new FolderSort(FolderSortKey.Modified, true);
            surface.Button("sort",newest ? "이름순" : "최신순",1227 + surface.WidthChange,toolbarY+8,136,42,() =>
            {
                _ = library.SetSortAsync(newest ? new(FolderSortKey.Name) : new(FolderSortKey.Modified,Descending:true));
                folderOffsets[location]=0;
                surface.ResetFocus();
            },type:Small);
            int pathEnd=DrawLocation(location,gallery ? 35 : 304,gallery ? 82 : 90,gallery ? 868 + surface.WidthChange : 545 + surface.WidthChange,path => LoadFolder(library,path), GoToParent);
            if (location.Length>0)
                surface.Tool("location-detail",Symbols.Link,"전체 경로 보기",pathEnd+10,gallery ? 77 : 85,() => ShowDetail("현재 폴더 경로",DisplayPath(location)),size:44);
            if (gallery) surface.Rule(35,194,surface.BrowserWidth-70);

            if (listing.Loading)
            {
                surface.Text("폴더를 읽는 중…", 35, 305, 850, Body);
                return;
            }
            if (listing.Error is not null)
            {
                surface.Text("폴더를 읽거나 설정을 저장하지 못했습니다", 35, 305, 850, Body, warning: true);
                surface.Text("드라이브 연결과 접근 권한을 확인하고 새로 고침을 누르세요.", 35, 350, 850, Small);
                if (listing.Entries.Count == 0) return;
            }
            if (listing.Entries.Count == 0)
            {
                surface.Text(location.Length == 0 ? "드라이브를 찾을 수 없습니다" : "열 수 있는 영상이 없습니다", 35, 305, 850, Body);
                surface.Text("다른 폴더를 열거나 새로 고침을 누르세요.", 35, 350, 850, Small);
                surface.Text(libraryStatus, 35, 628, 850, Small);
                return;
            }
            entries = listing.Entries;
            if (revealSelection)
            {
                string? desired = revealPath ?? listing.FocusedPath;
                revealPath = null;
                revealSelection = false;
                for (int i = 0; i < entries.Count; i++)
                    if (SamePath(entries[i].Path, desired))
                    {
                        folderOffsets[location] = i / pageSize * pageSize;
                        library.SetSelection(listing.SelectedPaths, desired);
                        break;
                    }
            }
            first = folderOffsets.GetValueOrDefault(location);
            rowStart = 209;
        }
        else
        {
            bool favorites = libraryTab == LibraryTab.Favorites;
            var paths = favorites ? player.History.FavoriteFolders : player.History.RecentFiles;
            entries = paths.Select(path => new LibraryEntry(path,
                MediaLibrary.DisplayName(path.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : path, favorites, default)).ToArray();
            if (entries.Count == 0)
            {
                surface.Text(favorites ? "저장한 폴더가 없습니다" : "최근에 본 영상이 없습니다", 35, 228, 850, Body);
                surface.Text(favorites ? "폴더 탭에서 저장을 누르면 여기에 나타납니다."
                    : "재생한 영상은 여기에 자동으로 표시됩니다.", 35, 269, 850, Small);
                return;
            }
            if (player.History.SaveError is not null)
                surface.Text("최근 영상과 즐겨찾기를 저장하지 못했습니다.", 35, 174, 850, Small, warning: true);
            first = shortcutOffset;
            rowStart = 209;
        }

        int stride = gallery ? 3 : 1;
        first = Math.Min(first, entries.Count - 1) / stride * stride;
        int lastPage = (entries.Count - 1) / pageSize;
        int nextFirst = first;
        bool pointerBusy = surface.IsDragging || input.RightTrigger >= .35f || input.LeftTrigger >= .35f || input.MouseHeld;
        int step = ReadStickScroll(pointerBusy ? 0 : input.LibraryY, StereoKit.Time.TotalUnscaled);
        if (triggerScroll != 0) { step = triggerScroll; triggerScroll = 0; }
        if (input.LibraryPage != 0)
            nextFirst = (input.LibraryPage < 0 ? Math.Max(0, first - 1) / pageSize
                : Math.Min(lastPage, first / pageSize + 1)) * pageSize;
        else if (step < 0)
            nextFirst = Math.Max(0, first - stride);
        else if (step > 0)
        {
            int lastFullWindow = Math.Max(0, ((entries.Count - 1) / stride + 1) * stride - pageSize);
            if (first < lastFullWindow) nextFirst = first + stride;
        }
        if (nextFirst != first)
        {
            SetFirst(nextFirst);
            first = nextFirst;
        }
        int pageIndex = first / pageSize;
        var displayed = entries.Skip(first).Take(pageSize).ToArray();
        if (libraryTab == LibraryTab.Folder)
        {
            string range = entries.Count > pageSize ? $"{first + 1}–{first + displayed.Length} / {entries.Count}" : $"{entries.Count}개 항목";
            surface.Text(listing.ReadingDurations ? "시간 읽는 중…" : range, 987 + surface.WidthChange, toolbarY + 29, 218, Small, right: true);
        }
        visibleLibraryPage = pageIndex + 1;
        visibleLibraryRows = displayed;
        var missing = libraryTab == LibraryTab.Folder ? null : CheckMissing(displayed);
        const int tableTop = 202;
        int tableBottom = surface.ContentHeight - 114;
        int footer = gallery ? surface.ContentHeight - 153 : tableBottom + 18;
        if (!gallery) surface.DetailsHeader(tableTop - 34, libraryTab == LibraryTab.Folder ? listing.Sort : null, key =>
        {
            _ = library.ToggleSortAsync(key);
            folderOffsets[location] = 0;
        });
        for (int index = 0; index < displayed.Length; index++)
        {
            var entry = displayed[index];
            bool marked = selected.Contains(entry.Path) && canSelect;
            bool playing = media.Loaded && SamePath(media.Path, entry.Path);
            bool absent = missing?.Contains(entry.Path) == true;
            string kind = absent ? "없음" : playing ? media.Paused ? "일시정지" : "재생 중"
                : entry.IsDirectory ? "폴더" : Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant();
            int columns=gallery ? 3 : 2;
            int columnWidth=(surface.BrowserWidth-50-(columns-1)*21)/columns;
            int left=25+index%columns*(columnWidth+21);
            int y=gallery ? rowStart+index/columns*193 : tableTop + index * rowHeight;
            int height = gallery ? 54 : rowHeight - 1;
            if (canSelect)
                surface.SelectionBox($"select-{index}", marked, gallery ? left+8 : 25, gallery ? y+6 : y, gallery ? 64 : 46, height, () =>
                {
                    library.ToggleSelection(entry.Path);
                    previewRow = entry;
                },overImage:gallery);
            PanelSurface.Transfer? transfer = marked && selectedPaths.Length > 0
                ? new($"{selectedPaths.Length}개 항목", () => AddToQueue(player, selectedPaths)) : null;
            string? modified = listing.Sort.Key == FolderSortKey.Modified && entry.ModifiedUtc != default
                ? entry.ModifiedUtc.ToLocalTime().ToString("yyyy.MM.dd", System.Globalization.CultureInfo.InvariantCulture) : null;
            string description = modified is null ? kind : $"{kind}    ·    {modified}";
            var preview = entry.IsDirectory || absent ? null : thumbnails.Find(entry.Path,entry.ModifiedUtc);
            void OpenEntry()
            {
                if (absent)
                {
                    previewRow = entry;
                    return;
                }
                if (entry.IsDirectory)
                {
                    LoadFolder(library, entry.Path);
                    SetLibraryTab(LibraryTab.Folder);
                }
                else
                {
                    if (canSelect) library.SetSelection(listing.SelectedPaths, entry.Path);
                    Go(Page.Player);
                    player.Execute("open", entry.Path);
                }
            }
            if (gallery)
                surface.FilmTile($"entry-{index}",entry.Name,description,left,y,columnWidth,OpenEntry,
                    marked || playing,entry.IsDirectory,preview,transfer);
            else
                surface.DetailRow($"entry-{index}",entry,y,height,OpenEntry,marked,playing,preview,
                    playing && double.IsFinite(media.Duration) && media.Duration>0 ? Clock(media.Duration) : durations.Find(entry),transfer);
        }

        if (canSelect)
        {
            surface.Tool("add-selected",Symbols.Add,"재생목록에 추가",35,footer,
                selectedPaths.Length > 0 ? () => AddToQueue(player, selectedPaths) : null,primary:selectedPaths.Length>0);
            surface.Tool("trash",Symbols.Trash,"휴지통으로 이동",103,footer,
                selectedEntries.Length > 0 && trashWork is null ? () =>
                {
                    trashConfirmation = library.PrepareRecycle(selectedEntries.Select(entry => entry.Path));
                    if (trashConfirmation is null)
                    {
                        libraryStatus = "선택이 바뀌었습니다. 다시 선택하세요.";
                        return;
                    }
                    trashPage = 0;
                    Go(Page.Trash);
                } : null);
            surface.Text($"{selectedEntries.Length}개 선택",183,footer+29,139,Small);
            string status = libraryStatus.Length > 0 ? libraryStatus : focusBrowser ? queueStatus : "";
            if (status.Length > 0) surface.Text(status,490,footer+29,597,Small);
        }
        if (libraryTab == LibraryTab.Recent)
        {
            surface.Button("recent-remove", "최근 목록에서 빼기", 35, footer + 4, 231, 49,
                previewRow is { } recent ? () =>
                {
                    player.History.RemoveRecentFile(recent.Path);
                    previewRow = null;
                    surface.ResetFocus();
                } : null, type: Small);
            surface.Button("recent-clear", "최근 기록 지우기", 276, footer + 4, 229, 49,
                () => Go(Page.ClearRecent), type: Small);
        }
        if (entries.Count > pageSize)
        {
            int count = (entries.Count + pageSize - 1) / pageSize;
            surface.Tool("prev",Symbols.Left,"이전 페이지",1121 + surface.WidthChange,footer,first>0 ? () => SetPage((first-1)/pageSize) : null);
            if (count > 3)
                surface.Button("page-jump", $"{pageIndex + 1} / {count}", 1187 + surface.WidthChange, footer + 4, 110, 49, () =>
                {
                    jumpPage = pageIndex;
                    jumpCount = count;
                    jumpGroup = pageIndex / JumpGroupSize;
                    chooseLibraryPage = SetPage;
                    Go(Page.PageJump);
                }, type: Small);
            else surface.Text($"{pageIndex + 1} / {count}", 1187 + surface.WidthChange, footer + 29, 110, Small, center: true);
            surface.Tool("next",Symbols.Right,"다음 페이지",1307 + surface.WidthChange,footer,pageIndex+1<count ? () => SetPage(pageIndex+1) : null);
        }

        void SetPage(int next) => SetFirst(next * pageSize);

        void SetFirst(int offset)
        {
            previewRow = null;
            surface.CancelDrag();
            surface.ResetFocus();
            if (libraryTab == LibraryTab.Folder) folderOffsets[location] = offset;
            else shortcutOffset = offset;
        }

        if (selectedEntries.Length > 1 && libraryTab == LibraryTab.Folder)
        {
            surface.Button("clear-selection","선택 해제",327,footer+8,143,43,() =>
                library.SetSelection([],listing.FocusedPath),type:Small);
            return;
        }
        var id = surface.PointedOrFocused();
        var focused = id?.StartsWith("entry-", StringComparison.Ordinal) == true &&
            int.TryParse(id.AsSpan(6), out int row) && row >= 0 && row < displayed.Length
                ? displayed[row] : previewRow is not null && displayed.Any(e => SamePath(e.Path, previewRow.Path))
                    ? previewRow : displayed.FirstOrDefault(e => SamePath(e.Path, listing.FocusedPath));
        previewRow = focused;
        focusedFile = focused?.Name;
        if (focused is not null)
        {
            if (gallery) DrawFilePreview(focused);
            else if (surface.DetailNameClipped(focused.Name, rowHeight - 1))
                surface.PathLink("full-name", focused.Name, 35, footer + 55, surface.BrowserWidth - 70, 32,
                    () => ShowDetail("전체 이름", focused.Name));
        }
    }

    void JumpToPage()
    {
        surface.Text("페이지 이동", 35, 48, 823, Title);
        surface.Button("back", "목록으로", 1008, 24, 177, 52, () => Go(Page.Files), type: Small);
        int start = jumpGroup * JumpGroupSize;
        int end = Math.Min(start + JumpGroupSize, jumpCount);
        surface.Text($"현재 {jumpPage + 1}페이지 · 전체 {jumpCount}페이지", 35, 132, 850, Body);
        for (int index = start; index < end; index++)
        {
            int target = index;
            int offset = index - start;
            surface.Button($"jump-{index + 1}", $"{index + 1}", 35 + offset % 5 * 233, 174 + offset / 5 * 94, 215, 76, () =>
            {
                chooseLibraryPage?.Invoke(target);
                Go(Page.Files);
            }, index == jumpPage ? Selected : Normal);
        }
        Pager(jumpGroup, jumpCount, 270, 575, next => jumpGroup = next, JumpGroupSize);
    }

    HashSet<string>? CheckMissing(LibraryEntry[] entries)
    {
        var paths = entries.Select(entry => entry.Path).ToArray();
        bool changed = !checkedLocations.SequenceEqual(paths, StringComparer.OrdinalIgnoreCase);
#if ANDROID
        if (changed) lastMissing = null;
        else if (missingTask?.IsCompletedSuccessfully == true) lastMissing = missingTask.Result;
        bool refresh = !changed && missingTask?.IsCompleted == true &&
            Environment.TickCount64 >= nextRemoteCheck && paths.Any(HeadsetSources.IsNetwork);
        if (changed || refresh)
        {
            checkedLocations = paths;
            nextRemoteCheck = Environment.TickCount64 + 30000;
            missingTask = Task.Run(() => entries.AsParallel().WithDegreeOfParallelism(3)
                .Where(entry => !HeadsetSources.Available(entry.Path,entry.IsDirectory))
                .Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
        return missingTask?.IsCompletedSuccessfully == true ? missingTask.Result : lastMissing;
#else
        if (changed)
        {
            checkedLocations = paths;
            missingTask = Task.Run(() => entries.Where(entry =>
                !(entry.IsDirectory ? Directory.Exists(entry.Path) : File.Exists(entry.Path)))
                .Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
        return missingTask?.IsCompletedSuccessfully == true ? missingTask.Result : null;
#endif
    }

    void ClearRecent(PlayerSession player)
    {
        surface.Text("최근 기록 지우기", 35, 48, 620, Title);
        surface.Text("이 프로필의 최근 영상 목록을 비울까요?", 35, 140, 850, Body);
        surface.Button("recent-clear-confirm", "기록 지우기", 35, 204, 240, 58, () =>
        {
            player.History.ClearRecentFiles();
            SetLibraryTab(LibraryTab.Recent);
            Go(Page.Files);
        }, Primary);
        surface.Button("back", "취소", 289, 204, 183, 58, () => Go(Page.Files));
    }

    void DrawFilePreview(LibraryEntry focused)
    {
        int bottom = surface.ContentHeight, width = surface.BrowserWidth - 70;
        surface.Rule(35, bottom - 84, width);
        var lines = surface.Wrap(focused.Name, width, Small);
        if (lines.Length <= 2)
        {
            for (int line = 0; line < lines.Length; line++)
                surface.Text(lines[line], 35, bottom - 59 + line * 26, width, Small);
            if (lines.Length == 1 && libraryTab != LibraryTab.Folder)
                surface.Text(DisplayPath(focused.Path), 35, bottom - 33, width, Small);
        }
        else
        {
            surface.Text(focused.Name, 35, bottom - 50, width - 232, Small);
            surface.Button("full-name", "전체 이름", width - 171, bottom - 73, 205, 53, () => ShowDetail("전체 이름", focused.Name));
        }
    }

    void FileName()
    {
        surface.Text(detailHeading, 35, 48, 600, Title);
        surface.Button("back", "목록으로", 990, 24, 195, 52, () => Go(Page.Files));
        if (fullName is null) return;
        string[] lines = surface.Wrap(fullName, ListWidth, Body);
        const int linesPerPage = 13;
        var visibleLines = lines.Skip(detailPage * linesPerPage).Take(linesPerPage).ToArray();
        for (int line = 0; line < visibleLines.Length; line++)
            surface.Text(visibleLines[line], 35, 130 + line * 39, ListWidth, Body);
        Pager(detailPage, lines.Length, 410, 673, next => detailPage = next, linesPerPage);
    }

    static bool SamePath(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    static string DisplayPath(string path) =>
#if ANDROID
        HeadsetSources.DisplayPath(path);
#else
        path.Replace('\\', '/');
#endif

    void ShowDetail(string title, string value)
    {
        detailHeading = title;
        fullName = value;
        detailPage = 0;
        Go(Page.FileName);
    }

    void OpenDrives(MediaLibrary library)
    {
        SetLibraryTab(LibraryTab.Folder);
        LoadFolder(library, "");
    }

    void PreviousFolder(MediaLibrary library)
    {
        if (folderBack.TryPop(out string? previous)) _ = library.NavigateAsync(previous);
        surface.ResetFocus();
    }

    void LoadFolder(MediaLibrary library, string location)
    {
        string current = library.Snapshot.Folder;
        if (!SamePath(current, location)) folderBack.Push(current);
        _ = library.NavigateAsync(location);
        surface.ResetFocus();
    }
}
