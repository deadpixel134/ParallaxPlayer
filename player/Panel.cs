using StereoKit;
using static ParallaxPlayer.PanelTone;
using static ParallaxPlayer.PanelType;

namespace ParallaxPlayer;

internal sealed partial class Panel(bool browseOnStart, WindowPlacements placements, string profile)
{
#if ANDROID
    const string StorageHome = "헤드셋 저장소";
#else
    const string StorageHome = "내 PC";
#endif
    enum Page { Player, Files, PageJump, FileName, QueueName, Trash, ClearRecent, Options, View, Tracks, ExplorerSettings, Controls, Help }

    readonly PanelSurface surface = new(placements);
    readonly PanelSurface secondaryTransport = new(placements);
    Pose pose;
    Pose hintPose;
    Pose secondaryPose;
    Page page;
    Page settingsOrigin;
    int originRevision;
    bool wasVisible, wasTransport, hasSecondaryTransport, wasLibrarySize;
    readonly bool[] moveStickHeld = new bool[2];
    readonly List<(int Hand, ControlAction Action)> deferredControls = new(4);
    bool stickHeld, rightTriggerHeld, leftTriggerHeld;
    bool focusedBrowser, wasBrowsing;
    int scrollDirection;
    double nextScrollAt;
    bool firstHideShown, endedLastFrame, hintVisible;
    double wakeNotBefore, hintUntil;
    (int Generation, Projection Projection, Packing Layout, bool Swap) comparisonSource;
    string? browserSource;
    int? retryingGeneration;
    int trackPage;
    bool subtitleTracks, trackAttempted;

    internal string? ActivePage => guideActive ? "Tutorial" : wasVisible ? page.ToString() : null;
    internal bool ShadeVideo => guideActive || wasVisible && page != Page.Player;

    internal object? LibraryDiagnostics(PlayerSession player)
    {
        if (!wasVisible || page is not (Page.Files or Page.PageJump or Page.QueueName)) return null;
        var listing = player.Library.Snapshot;
        return new
        {
            page = page.ToString(), listing.Folder, listing.Loading, listing.Sort, number = visibleLibraryPage,
            rows = visibleLibraryRows.Select(entry => entry.Name).ToArray(), listing.SelectedPaths, listing.FocusedPath,
            queue = player.Library.Playlists.Current.Select(entry => entry.Path).ToArray(),
            saved = player.Library.Playlists.Saved, targets = surface.PointerLayout
        };
    }

    public void Draw(PlayerSession player)
    {
        var input = PanelInput.Read();
#if DEBUG
        input = ProbeInput(input, player);
#endif
        if (ShowGuide(input))
        {
#if DEBUG
            ProbeFrame(player, true);
#endif
            return;
        }
        var state = player.State;
        ReadLibraryWork(player);
        var media = state.Media;
        bool playable = media.Loaded && media.Status != "Error";
        if (browseOnStart)
        {
            browseOnStart = false;
            if (state.PanelVisible && player.CurrentFile.Length == 0) OpenBrowser(player, media);
        }
        if (retryingGeneration != media.Generation) retryingGeneration = null;
        var source = (media.Generation, state.Projection, state.Layout, state.Swap);
        if (comparisonSource != source)
        {
            comparisonSource = source;
            endedLastFrame = false;
            surface.CancelDrag();
            secondaryTransport.CancelDrag();
        }
        double now = Time.TotalUnscaled;
        bool rightClick = TriggerPressed(input.RightTrigger, ref rightTriggerHeld);
        bool leftClick = TriggerPressed(input.LeftTrigger, ref leftTriggerHeld);
        bool browsing = state.PanelVisible && page is (Page.Files or Page.PageJump or Page.FileName or Page.QueueName or Page.Trash or Page.ClearRecent);
        float scroll = input.LibraryY;
        bool openXR = Backend.XRType == BackendXRType.OpenXR;
        deferredControls.Clear();
        bool Moving(int hand) => player.FlatMoveSource == hand || surface.MovingWith(hand) || secondaryTransport.MovingWith(hand);
        void FinishGrips()
        {
            foreach (var control in deferredControls)
                if (!Moving(control.Hand)) RunControl(control.Action, player, state, now);
        }
        ReadHand(input.Left, false);
        ReadHand(input.Right, true);
        input = input with { LibraryY = scroll };
        void ReadHand(Controller? sourceHand, bool right)
        {
            int owner = right ? 0 : 1;
            var stickPosition = sourceHand?.stick ?? Vec2.Zero;
            if (Math.Max(Math.Abs(stickPosition.x), Math.Abs(stickPosition.y)) <= .15f) moveStickHeld[owner] = false;
            else if (Moving(owner)) moveStickHeld[owner] = true;
            foreach (var key in ControllerBindings.Inputs)
            {
                if ((key >= ControlInput.A) != right || key is ControlInput.RightTrigger or ControlInput.LeftTrigger) continue;
                float value = sourceHand is {} hand ? Strength(key, hand, openXR) : 0;
                var action = player.Bindings.Get(browsing, key);
                ref bool held = ref heldControls[(int)key];
                bool pressed = !held && value >= .72f;
                held = value >= (held ? .35f : .72f);
                bool directional = key is ControlInput.LeftLeft or ControlInput.LeftRight or ControlInput.RightLeft or ControlInput.RightRight
                    or ControlInput.LeftUp or ControlInput.LeftDown or ControlInput.RightUp or ControlInput.RightDown;
                if (directional && moveStickHeld[owner]) continue;
                if (directional || key is ControlInput.LeftGrip or ControlInput.RightGrip)
                {
                    if (Moving(right ? 0 : 1)) continue;
                    if (right ? rightClick : leftClick)
                    {
                        if (pressed) deferredControls.Add((owner, action));
                        continue;
                    }
                }
                if (action == ControlAction.ScrollUp) scroll += value;
                else if (action == ControlAction.ScrollDown) scroll -= value;
                else if (pressed) RunControl(action, player, state, now);
            }
        }
        void EmptyTriggers(PanelInput free)
        {
            if (rightClick && input.Right != null && free.RightRay.HasValue)
                RunControl(player.Bindings.Get(browsing, ControlInput.RightTrigger), player, state, now);
            if (leftClick && input.Left != null && free.LeftRay.HasValue)
                RunControl(player.Bindings.Get(browsing, ControlInput.LeftTrigger), player, state, now);
        }
        bool button = input.Panel || input.Menu;
        bool flatHandled = !state.PanelVisible || player.FlatCaptured;
        bool flatUsed = flatHandled && player.ResizeFlat(input, rightClick, leftClick);
        // A captured ray can move across another window before release.
        if (flatUsed) input = input with { RightRay = null, LeftRay = null, MouseRay = null, MouseClick = false };
        if (!state.PanelVisible && !flatUsed && (rightClick || leftClick)) EmptyTriggers(player.MaskFlat(input));
        bool wake = !flatUsed && !state.PanelVisible && !wasVisible && now >= wakeNotBefore && (leftClick && input.Left == null || rightClick && input.Right == null);
        bool recenter = input.Recenter;
        if (recenter)
            player.Execute("recenter");

        // A held stick must return to its center before submitting another seek.
        float stick = MathF.Abs(input.Stick);
        if (playable)
        {
            if (input.Play) player.Execute("toggle");
            if (input.Seek != 0) Skip(player, 5 * input.Seek);
            else if (page is not (Page.Files or Page.PageJump or Page.FileName or Page.QueueName or Page.Trash or Page.ClearRecent) &&
                !stickHeld && stick >= .72f) Skip(player, player.Bindings.SeekSeconds * Math.Sign(input.Stick));
        }
        stickHeld = stick >= (stickHeld ? .35f : .72f);

        if (input.Compare && CanCorrect(player, state))
            player.Execute("comfort");

        if (button && playable)
            player.Execute("panel");
        else if (wake && playable)
            player.Execute("panel", "on");
        else if (input.Back || button && page != Page.Player)
            Back(player, media);

        state = player.State;
        bool visible = state.PanelVisible;
        bool ended = media.Loaded && media.Ended;
        hintVisible = false;
        if (!visible)
        {
            wasBrowsing = false;
            hasSecondaryTransport = false;
            if (wasVisible)
            {
                Go(Page.Player, userNavigation: false);
                wakeNotBefore = now + .25;
            }
            if (media.Loaded && (!firstHideShown || ended && !endedLastFrame))
            {
                hintPose = PanelSurface.Anchor(Input.Head);
                hintUntil = now + 2.4;
                firstHideShown = true;
            }
            endedLastFrame = ended;
            hintVisible = now < hintUntil;
            if (hintVisible) surface.Hint(hintPose, "메뉴 버튼으로 재생바 열기");
            surface.SubmitLabels();
            wasVisible = false;
            FinishGrips();
#if DEBUG
            ProbeFrame(player, false);
#endif
            return;
        }

        var drawnPage = page;
        bool transport = playable && drawnPage == Page.Player;
        bool secondary = playable && !transport;
        bool useLibrarySize = drawnPage is Page.Files or Page.PageJump or Page.FileName or Page.Trash or Page.QueueName or Page.View or Page.Options or Page.Tracks or Page.ExplorerSettings or Page.Controls;
        bool originChanged = originRevision != player.OriginRevision;
        originRevision = player.OriginRevision;
        Pose head = originChanged ? state.Anchor : Input.Head;
        if (!wasVisible || originChanged || wasTransport != transport || wasLibrarySize != useLibrarySize)
            pose = useLibrarySize ? head : transport ? PanelSurface.TransportAnchor(head) : PanelSurface.Anchor(head);
        wasLibrarySize = useLibrarySize;
        bool focusBrowser = drawnPage == Page.Files && (browserFocusOverride ?? (libraryTab == LibraryTab.Folder && player.History.ExpandExplorer));
        if (secondary && (!hasSecondaryTransport || originChanged || focusBrowser != focusedBrowser))
            secondaryPose = PanelSurface.TransportAnchor(head, secondary: true, belowLibrary: focusBrowser);
        if (wasBrowsing && drawnPage == Page.Files && focusBrowser != focusedBrowser)
            placements.PanelsToggled();
        wasBrowsing = drawnPage == Page.Files;
        focusedBrowser = focusBrowser;
        hasSecondaryTransport = secondary;
        wasTransport = transport;
        hintUntil = 0;
        endedLastFrame = ended;
        bool acceptClick = wasVisible;
        wasVisible = true;
        bool detailedList = drawnPage == Page.Files && libraryTab == LibraryTab.Folder && player.Library.DetailedView;
        var primaryInput = secondary && secondaryTransport.IsDragging
            ? input with { RightRay = null, LeftRay = null, MouseRay = null, MouseClick = false }
            : secondary && !surface.IsDragging ? surface.MaskTransport(secondaryPose, input) : input;
        surface.Begin(pose, primaryInput, acceptClick && rightClick, acceptClick && leftClick, transport, useLibrarySize, drawnPage == Page.Files, focusBrowser, detailedList);
        switch (drawnPage)
        {
            case Page.Player:
                if (transport) Transport(surface, player, state);
                else Welcome(player, media);
                break;
            case Page.Files: Files(player, media, focusBrowser, input); break;
            case Page.PageJump: JumpToPage(); break;
            case Page.FileName: FileName(); break;
            case Page.QueueName: NameQueue(player); break;
            case Page.Trash: ConfirmTrash(player); break;
            case Page.ClearRecent: ClearRecent(player); break;
            case Page.Options: Options(player, state); break;
            case Page.View: View(player, state); break;
            case Page.Tracks: Tracks(player, state); break;
            case Page.ExplorerSettings: ExplorerSettings(player); break;

            case Page.Controls: Controls(player.Bindings); break;
            case Page.Help: Help(); break;
        }

        if (page == Page.Help)
            surface.Button("tutorial", "첫 사용 안내 다시 보기", 35, 506, 510, 49, StartGuide);
        surface.End(input.FocusMove, input.Activate);
        if (secondary)
        {
            bool samePage = page == drawnPage;
            var dockInput = secondaryTransport.IsDragging ? input : surface.MaskCoveredPointers(input);
            if (!samePage) dockInput = dockInput with { MouseClick = false };
            secondaryTransport.Begin(secondaryPose, dockInput, samePage && acceptClick && rightClick,
                samePage && acceptClick && leftClick, transport: true);
            Transport(secondaryTransport, player, state);
            secondaryTransport.End(0, false);
        }
        var movieInput = surface.MaskCoveredPointers(input);
        if (secondary) movieInput = secondaryTransport.MaskCoveredPointers(movieInput);
        if (!flatHandled && !player.ResizeFlat(movieInput, rightClick, leftClick) && (rightClick || leftClick))
            EmptyTriggers(player.MaskFlat(movieInput));
        surface.SubmitLabels();
        secondaryTransport.SubmitLabels();
        FinishGrips();
#if DEBUG
        ProbeFrame(player, true);
#endif
    }

    static bool TriggerPressed(float value, ref bool held)
    {
        bool pressed = !held && value >= .65f;
        held = value >= (held ? .35f : .65f);
        return pressed;
    }

    static void Skip(PlayerSession player, int seconds) =>
        player.Execute("skip", Mpv.Seconds(seconds));

    void Go(Page next, bool userNavigation = true)
    {
        if (userNavigation && wasVisible && page != next &&
            (page is Page.Player or Page.Files || next is Page.Player or Page.Files))
            placements.PanelsToggled();
        triggerScroll = scrollDirection = 0;
        if (next == Page.ExplorerSettings && sortReset?.IsCompleted == true) sortReset = null;
        if (next is Page.View or Page.Options or Page.Tracks or Page.ExplorerSettings or Page.Controls && page is Page.Player or Page.Files)
            settingsOrigin = page;
        if (page == Page.QueueName && next != Page.QueueName) Platform.KeyboardShow(false, TextContext.Text);
        if (page == Page.Trash && next != Page.Trash) trashConfirmation = null;
        if (page == Page.PageJump && next != Page.PageJump) chooseLibraryPage = null;
        page = next;
        surface.CancelDrag();
        secondaryTransport.CancelDrag();
        surface.ResetFocus();
    }

    void Back(PlayerSession player, MediaState media)
    {
        if (page is Page.View or Page.Options or Page.Tracks or Page.ExplorerSettings or Page.Controls) Go(settingsOrigin);
        else if (page is Page.PageJump or Page.FileName or Page.QueueName or Page.Trash or Page.ClearRecent) Go(Page.Files);
        else if (page != Page.Player) Go(Page.Player);
        else if (media.Loaded) player.Execute("panel", "off");
    }

    void Heading(string title, Action? hide = null)
    {
        surface.Text(title, 35, 48, 660, Title);
        surface.Button(hide is null ? "back" : "hide", hide is null ? "돌아가기" : "접기",
            690, 24, 195, 52, hide ?? (() => Go(page == Page.Options ? settingsOrigin : Page.Player)));
    }

    void Transport(PanelSurface controls, PlayerSession player, PlayerState state)
    {
        var media = state.Media;
        controls.IconButton("hide", TransportIcon.Hide, "조작 바 접기", 827, 169, 66, 48, () => player.Execute("panel", "off"));
        controls.Tool("previous-file", Symbols.Prev, "이전 파일", 24, 168, () => player.Execute("previous-file"), size: 50);
        controls.Tool("next-file", Symbols.Next, "다음 파일", 80, 168, () => player.Execute("next-file"), size: 50);
        controls.Text(MediaLibrary.DisplayName(media.Path), 146, 194, 451, Small);
        string status = media.Ended ? "재생 완료" : media.Paused ? "일시정지" : "재생 중";
        controls.Text(status, 608, 194, 202, Small, right: true);
        double shown = media.Position;
        if (double.IsFinite(media.Duration) && media.Duration > 0)
        {
            float fraction = controls.Range("seek", media.Position / media.Duration, 136, 221, 648, 49,
                value => player.Execute("seek", Mpv.Seconds(value * media.Duration)), "시간 이동 · 원하는 위치까지 끌어 놓기");
            shown = fraction * media.Duration;
        }
        controls.Text(Clock(shown), 29, 245, 93, Small);
        controls.Text(Clock(media.Duration), 795, 245, 95, Small, right: true);

        const int y = 281, h = 70;
        int seconds = player.Bindings.SeekSeconds;
        string interval = ControllerBindings.IntervalLabel(seconds);
        controls.IconButton("rewind", TransportIcon.Back, $"{interval} 뒤로", 29, y, 71, h, () => Skip(player, -seconds), seekSeconds: seconds);
        bool play = media.Paused || media.Ended;
        controls.IconButton("play", media.Ended ? TransportIcon.Replay : play ? TransportIcon.Play : TransportIcon.Pause,
            media.Ended ? "처음부터 다시 재생" : play ? "재생" : "일시정지",
            108, y, 88, h, () =>
            {
                if (play) player.Execute("panel", "off");
                player.Execute("toggle");
            }, Primary);
        controls.IconButton("forward", TransportIcon.Forward, $"{interval} 앞으로", 204, y, 69, h, () => Skip(player, seconds), seekSeconds: seconds);
        controls.IconButton("recenter", TransportIcon.Center, "정면 재정렬", 281, y, 58, h, () => player.Execute("recenter"));
        controls.IconButton("mute", media.Muted ? TransportIcon.Mute : TransportIcon.Volume,
            media.Muted ? "음소거 해제" : $"음소거 · 음량 {media.Volume:0}%", 349, y, 61, h, () => player.Execute("mute"));
        controls.Range("volume", media.Muted ? 0 : media.Volume / 100, 418, y, 126, h,
            value => player.Execute("volume", Math.Round(100 * value).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            media.Muted ? "음량 조절 · 현재 음소거" : $"음량 조절 · {media.Volume:0}%");

        controls.IconButton("tracks", TransportIcon.Subtitles, "자막 선택", 552, y, 70, h, () => ShowTracks(true),
            media.Subtitle is not ("" or "no") ? Selected : Normal);
        if (CanCorrect(player, state))
        {
            bool applied = ComfortOutputIsCorrected(state);
            string tip = applied ? "보정 적용 중 · 원본과 비교" : state.ComfortStatus == "Vetoed"
                ? ComfortOutputLabel(state) : state.ComfortEnabled
                    ? "현재 원본 · 보정값 분석 중" : "원본 재생 · 실험 보정";
            controls.Switch("comfort","",630,y,80,state.ComfortPreferred,() => player.Execute("comfort"),"자동 시차 보정 · "+tip);
        }
        int filesX = CanCorrect(player, state) ? 718 : 630;
        controls.Tool("files", Symbols.Folder, "영상 라이브러리 열기", filesX+(807-filesX-h)/2, y, () => OpenBrowser(player, media), size:h);
        controls.Tool("options", Symbols.Settings, "영상 설정", 818, y, () => Go(Page.View), size:h);
    }

    void ShowTracks(bool subtitles)
    {
        SetTrackType(subtitles);
        Go(Page.Tracks);
    }

    void Options(PlayerSession player, PlayerState state)
    {
        SettingsHeader();
        surface.Text("재생 속도",35,222,616,Section);
        surface.Rule(35,254,616);
        surface.Text("파일",709,222,476,Section);
        surface.Rule(709,254,476);
        surface.Text(MediaLibrary.DisplayName(state.Media.Path),709,300,476,Small);
        surface.Button("files","다른 파일 열기",709,341,231,61,() => OpenBrowser(player,state.Media));
        surface.Button("close","영상 닫기",953,341,232,61,state.Media.Loaded ? () =>
        {
            Go(Page.Player);
            player.Execute("close");
        } : null);
        surface.Button("help","조작 안내",709,438,231,58,() => Go(Page.Help));
        double[] speeds = [.5, 1, 1.5, 2];
        for (int i = 0; i < speeds.Length; i++)
        {
            double rate = speeds[i];
            string value = rate.ToString(System.Globalization.CultureInfo.InvariantCulture);
            surface.Button("speed-" + value, value + "×", 35 + i * 157, 283, 145, 62,
                state.Media.Loaded ? () => player.Execute("speed", value) : null, Math.Abs(state.Media.Speed - rate) < .01 ? Selected : Normal);
        }
        var options = placements.Options;
        surface.Text("위치 및 크기 초기화",35,399,616,Section);
        surface.Rule(35,431,616);
        surface.Switch("reset-recenter","각도 재설정 시",35,448,616,options.Recenter,
            () => placements.ChangeOptions(o => o with { Recenter = !o.Recenter }));
        surface.Switch("reset-visibility","버튼 또는 트리거로 창을 열거나 닫을 때",35,528,616,options.Visibility,
            () => placements.ChangeOptions(o => o with { Visibility = !o.Visibility }));
        surface.Switch("reset-startup","프로그램을 다시 켤 때",35,608,616,options.Startup,
            () => placements.ChangeOptions(o => o with { Startup = !o.Startup }));
        if (player.CanRetryVR) Fallback(player, 520, 709);
    }

    void Welcome(PlayerSession player, MediaState media)
    {
        surface.Text("Parallax Player", 35, 48, 600, Title);
        surface.Button("help", "조작 안내", 690, 24, 195, 52, () => Go(Page.Help));
        if (media.Status == "Error" && retryingGeneration is null)
        {
            surface.Text("영상을 열 수 없습니다", 35, 148, 850, Title, warning: true);
            surface.Text(MediaLibrary.DisplayName(media.Path), 35, 197, 850, Body);
            surface.Text(MediaError(media.Error), 35, 237, 850, Small);
            surface.Button("retry", "다시 시도", 35, 295, 249, 65, () =>
            {
                retryingGeneration = media.Generation;
                player.Execute("retry");
            }, Primary);
            surface.Button("files", "다른 파일 열기", 296, 295, 276, 65, () => OpenBrowser(player, media));
        }
        else if (media.Status == "Opening" || media.Path.Length > 0)
        {
            surface.Text(retryingGeneration is null ? "영상을 여는 중" : "영상을 다시 여는 중", 35, 148, 850, Title);
            surface.Text(MediaLibrary.DisplayName(media.Path), 35, 201, 850, Body);
            surface.Button("files", "다른 파일 열기", 35, 266, 268, 65, () => OpenBrowser(player, media));
        }
        else
        {
            surface.Text("PC에서 영상 열기", 35, 148, 850, Title);
            surface.Text("폴더를 찾고 파일을 선택하면 바로 재생합니다.", 35, 200, 850, Body);
            surface.Button("files", "파일 찾아보기", 35, 251, 304, 65, () => OpenBrowser(player, media), Primary);
            surface.Button("recent", "최근 영상", 354, 251, 240, 65, () => OpenBrowser(player, media, LibraryTab.Recent));
            surface.Button("settings", "영상 설정", 608, 251, 188, 65, () => Go(Page.View));
        }

        surface.Rule(35, 397, 850);
        if (player.CanRetryVR) Fallback(player, 419);
        else surface.Text("컨트롤러로 항목을 가리킨 뒤 트리거를 누르세요.", 35, 442, 850, Body);
    }

    void Fallback(PlayerSession player, int y, int x = 35)
    {
        surface.Button("retry-vr", "VR 다시 연결", x, y, 246, 52, () => player.Execute("restart-vr"));
        surface.Text("Quest의 Virtual Desktop에서 이 PC에 연결하거나", x, y + 67, 1185 - x, Small);
        surface.Text("Quest Link에서 Air Link를 시작한 뒤 다시 연결하세요.", x, y + 93, 1185 - x, Small);
    }

    void SettingsHeader()
    {
        surface.Text(page == Page.ExplorerSettings ? "탐색기 설정" : "영상 설정",35,48,840,Title);
        surface.Tool("back", Symbols.Close,"설정 닫기",1129,20,() => Go(settingsOrigin));
        surface.Tab("view","영상 · 입체",35,102,216,page==Page.View,() => Go(Page.View));
        surface.Tab("playback-settings","재생 설정",266,102,206,page==Page.Options,() => Go(Page.Options));
        surface.Tab("tracks","오디오 · 자막",487,102,235,page==Page.Tracks,() => ShowTracks(false));
        surface.Tab("controls", "컨트롤", 935, 102, 250, page == Page.Controls, () => Go(Page.Controls));
        surface.Tab("explorer-settings","탐색기",737,102,183,page==Page.ExplorerSettings,() => Go(Page.ExplorerSettings));
    }

    Task<bool>? sortReset;

    void ExplorerSettings(PlayerSession player)
    {
        SettingsHeader();
        var history = player.History;
        surface.Text("한 페이지에 보이는 행", 35, 221, 690, Section);
        surface.Rule(35, 254, 1150);
        int[] choices = [8, 12, 16];
        for (int i = 0; i < choices.Length; i++)
        {
            int rows = choices[i];
            surface.Choice($"list-rows-{rows}", $"{rows}행", 35 + i * 201, 281, 185, 60, () =>
            {
                string folder = player.Library.Snapshot.Folder;
                if (player.Library.DetailedView && folderOffsets.TryGetValue(folder, out int previous))
                    folderOffsets[folder] = previous / rows * rows;
                history.SetListRows(rows);
            }, history.ListRows == rows);
        }
        surface.Switch("expand-on-open", "탐색기를 확대해서 열기", 35, 383, 681, history.ExpandExplorer, () =>
        {
            browserFocusOverride = null;
            history.SetExpandExplorer(!history.ExpandExplorer);
        });
        surface.Switch("folder-details", "현재 폴더를 목록으로 보기", 35, 473, 681,
            player.Library.DetailedView, player.Library.ToggleDetailedView);
        surface.Text("스크롤 조작은 컨트롤 탭의 탐색용 배치에서 바꿀 수 있습니다.", 35, 566, 1120, Small);
        surface.Button("reset-folder-sorts", "모든 폴더 정렬 초기화", 35, 620, 410, 60,
            sortReset is { IsCompleted: false } ? null : () => sortReset = player.Library.ResetFolderSortsAsync());
        string resetHint = sortReset switch {
            null => "기본 정렬 · 파일명 오름차순",
            { IsCompleted: false } => "초기화 중…",
            { IsCompletedSuccessfully: true, Result: true } => "파일명 오름차순으로 초기화했습니다.",
            _ => "저장하지 못했습니다. 다시 시도하세요."
        };
        surface.Text(resetHint, 474, 650, 700, Small);
        if (history.SaveError is not null) surface.Text(history.SaveError, 35, 588, 1115, Small, warning: true);
    }

    internal static readonly string[] SensitivityLabels = ["낮음", "보통", "높음"];

    void View(PlayerSession player, PlayerState state)
    {
        SettingsHeader();
        surface.Text("영상 형식", 35, 221, 616, Section);
        surface.Rule(35,254,616);
        surface.Text("투영 방식", 35, 294, 232, Small);
        string evidence = state.FormatStatus switch
        {
            "Inspecting" => "자동 분석 중",
            "Metadata" => "파일 정보로 감지",
            "Filename" => "파일명으로 감지",
            "Image" => "영상에서 감지",
            "Uncertain" => "형식을 확인해 주세요",
            "Unsupported" => "지원하지 않는 형식 정보",
            "Unavailable" => "자동 감지를 사용할 수 없음",
            "Manual" => "직접 선택한 형식",
            _ => ""
        };
        surface.Text(evidence, 261, 294, 390, Small, right: true);
        var projections = Enum.GetValues<Projection>();
        for (int i=0;i<projections.Length;i++)
        {
            var selected = projections[i];
            surface.Choice($"projection-{selected}", ProjectionName(selected), 35+i%3*209, 324+i/3*64, 198, 54,
                () =>
                {
                    player.Execute("projection", selected.ToString());
                    if (selected == Projection.Fisheye360 && state.Layout == Packing.Mono)
                        player.Execute("layout", "SBS");
                }, state.Projection == selected);
        }
        bool dualLens = state.Projection == Projection.Fisheye360;
        surface.Text(dualLens ? "앞뒤 렌즈 배치" : "스테레오 배치", 35, 487, 616, Small);
        int col=0;
        foreach (var layout in Enum.GetValues<Packing>())
        {
            surface.Choice($"layout-{layout}", LayoutName(layout), 35+col++*209, 516, 198, 55,
                dualLens && layout == Packing.Mono ? null : () => player.Execute("layout", layout.ToString()),
                state.Layout == layout);
        }
        if (state.Layout != Packing.Mono)
        {
            surface.Switch("swap", dualLens ? "앞뒤 렌즈 교환" : "좌우 눈 교환", 35, 600, 320, state.Swap,
                () => player.Execute("swap"));
            string order = dualLens ? state.Swap ? "첫 렌즈 · 후면" : "첫 렌즈 · 정면"
                : state.EyeOrderUncertain ? "눈 순서 미확인" : state.Swap ? "오른눈 먼저" : "왼눈 먼저";
            surface.Text(order, 374, 634, 277, Small);
        }

        const int x = 709, w = 476;
        surface.Text("입체 보정", x, 221, w, Section);
        surface.Rule(x,254,w);
        surface.LensMark(x+390,191,state.ComfortPreferred);
        surface.Switch("comfort-toggle","자동 시차 보정",x,290,w,state.ComfortPreferred,
            () => player.Execute("comfort",state.ComfortPreferred ? "off" : "on"));
        surface.Text(ComfortOutputLabel(state),x+6,400,w-6,Small);
        if (state.Projection is Projection.Fisheye or Projection.Fisheye360)
        {
            surface.Text("렌즈 화각", x, 515, 280, Section);
            surface.Text($"{state.FisheyeFov:0}°",x+286,515,w-286,Body,right:true);
            surface.Range("lens-fov", (state.FisheyeFov-90)/150, x, 553, w, 58,
                f => player.Execute("fov", Mpv.Seconds(Math.Round(90+150*f))), "렌즈 화각");
            surface.Button("fov-less","−5°", x, 627, 151, 53, state.FisheyeFov <= 90 ? null : () =>
                player.Execute("fov", Mpv.Seconds(Math.Max(90,state.FisheyeFov-5))));
            surface.Button("fov-more","+5°", x+164, 627, 151, 53, state.FisheyeFov >= 240 ? null : () =>
                player.Execute("fov", Mpv.Seconds(Math.Min(240,state.FisheyeFov+5))));
        }
        else
        {
            surface.Text("보정 강도",x,462,w-120,Body);
            surface.Text($"{state.ComfortStrength}%",x+w-120,462,120,Body,right:true);
            surface.Range("comfort-strength",(state.ComfortStrength-10)/90.0,x,488,w,52,
                f => player.Execute("comfort-strength",(10+10*(int)Math.Round(9*f)).ToString()),"양쪽 영상을 움직이는 양");
            surface.Text("반응 민감도",x,584,w,Body);
            for (int i=0;i<SensitivityLabels.Length;i++)
            {
                int level=i;
                surface.Choice($"comfort-sensitivity-{i}",SensitivityLabels[i],x+i*161,615,153,54,
                    () => player.Execute("comfort-sensitivity",level.ToString()),state.ComfortSensitivity==level);
            }
            surface.Text("낮을수록 작은 깊이 변화에 덜 반응합니다.",x,701,w,Small);
        }
    }

    internal static string ComfortOutputLabel(PlayerState state) => state.ComfortStatus switch
    {
        "Unavailable" => "현재 출력 · 원본 (보정 사용 불가)",
        "Incompatible" => "스테레오 VR180에서 적용",
        "Vetoed" => "원본 · " + (state.ComfortReason ?? "좌우 대응 확인 중"),
        _ when !state.ComfortPreferred => "현재 출력 · 원본",
        _ when ComfortOutputIsCorrected(state) => $"전체 영상 정렬 · 좌우 각도차 {(state.PresentedOffset.Left-state.PresentedOffset.Right)*180:+0.0;-0.0;0.0}°",
        _ => "현재 출력 · 분석 중"
    };

    void Tracks(PlayerSession player, PlayerState state)
    {
        var media = state.Media;
        SettingsHeader();
        surface.Button("audio-tab", "오디오", 35, 192, 201, 50, () => SetTrackType(false), !subtitleTracks ? Selected : Normal);
        surface.Button("subtitle-tab", "자막", 246, 192, 201, 50, () => SetTrackType(true), subtitleTracks ? Selected : Normal);
        string type = subtitleTracks ? "sub" : "audio";
        var tracks = media.Tracks.Where(t => t.Type == type).ToList();
        if (subtitleTracks) tracks.Insert(0, new("sub", "no", "자막 끄기"));
        string selected = subtitleTracks ? media.Subtitle : media.Audio;
        if (tracks.Count == 0)
        {
            surface.Text("선택할 오디오 트랙이 없습니다.", 35, 301, 850, Body);
            return;
        }
        if (subtitleTracks && tracks.Count == 1)
            surface.Text("이 영상에서 자막 트랙을 찾을 수 없습니다.", 474, 219, 690, Small);
        int pageSize = subtitleTracks ? 4 : PageSize;
        trackPage = Math.Min(trackPage, (tracks.Count - 1) / pageSize);
        int row = 0;
        foreach (var track in tracks.Skip(trackPage * pageSize).Take(pageSize))
        {
            bool current = track.Id == selected;
            string title = string.IsNullOrWhiteSpace(track.Label) || track.Label == track.Id
                ? $"트랙 {track.Id}" : track.Label;
            if (subtitleTracks && track.Id != "no")
                title = (track.External ? "외부 파일 · " : "영상 내장 · ") + title;
            if (!track.Supported)
                title = title.Replace($"{track.Codec} (unsupported image subtitle)", "이미지 자막은 지원하지 않음", StringComparison.Ordinal);
            else if (track.Codec is "ass" or "ssa")
                title = title.Replace("ASS plain text", "ASS 텍스트만 표시", StringComparison.Ordinal);
            surface.Row($"track-{track.Id}", title, !track.Supported ? "미지원" : current ? "선택됨" : "",
                35, 266 + row * 68, 1150, 59, track.Supported
                    ? () =>
                    {
                        trackAttempted = true;
                        player.Execute(subtitleTracks ? "subtitle" : "audio", track.Id);
                    } : null, current);
            row++;
        }
        Pager(trackPage, tracks.Count, 240, subtitleTracks ? 538 : 609, next => trackPage = next, pageSize);
        if (subtitleTracks)
        {
            surface.Text($"자막 거리   {state.CaptionDistance:0.##}m", 35, 627, 850, Body);
            double[] distances = [.5, .75, 1.25, 2, 3];
            for (int i = 0; i < distances.Length; i++)
            {
                double meters = distances[i];
                string value = meters.ToString(System.Globalization.CultureInfo.InvariantCulture);
                surface.Button("caption-" + value, value + "m", 35 + i * 171, 656, 161, 52,
                    () => player.Execute("caption-distance", value),
                    Math.Abs(state.CaptionDistance - meters) < .01 ? Selected : Normal, Small);
            }
        }
        if (trackAttempted && media.Error.Length > 0)
            surface.Text("트랙을 바꾸지 못했습니다. 다시 선택하거나 다른 트랙을 고르세요.", 35, 731, 1150, Small, warning: true);
    }

    void SetTrackType(bool subtitles)
    {
        subtitleTracks = subtitles;
        trackAttempted = false;
        trackPage = 0;
        surface.ResetFocus();
    }

    const int PageSize = 5;
    void Pager(int index, int total, int x, int y, Action<int> select, int pageSize = PageSize)
    {
        int count = (total + pageSize - 1) / pageSize;
        if (count <= 1) return;
        surface.Button("prev", "이전", x, y, 146, 51, index > 0 ? () => ChangePage(index - 1) : null);
        surface.Text($"{index + 1} / {count}", x + 176, y + 25, 260, Small, center: true);
        surface.Button("next", "다음", x + 499, y, 146, 51, index + 1 < count ? () => ChangePage(index + 1) : null);

        void ChangePage(int next)
        {
            select(next);
            surface.ResetFocus();
        }
    }

    static bool CanCorrect(PlayerSession player, PlayerState state) =>
        player.ComfortAvailable && state.ComfortCapable && state.Media.Loaded && state.Media.Status != "Error";

    static bool ComfortOutputIsCorrected(PlayerState state) =>
        state.ComfortPreferred && state.ComfortApplied;

    void Help()
    {
        Heading("기본 조작 안내");
        surface.Text("컨트롤러로 가리키고 트리거를 눌러 선택", 35, 120, 850, Body);
        surface.Rule(35, 156, 850);
        HelpRow(184, "선택", "트리거 · 손가락 집기", "위/아래 · Enter");
        HelpRow(233, "패널 열기 · 접기", "B · 메뉴", "Tab");
        HelpRow(282, "패널 다시 열기", "양쪽 트리거", "");
        HelpRow(331, "재생 · 일시정지", "A", "Space");
        HelpRow(380, "앞뒤 이동", "오른쪽 스틱 좌우 · 공통 간격", "좌우 화살표 · 5초");
        HelpRow(429, "정면 재정렬", "X", "R");
        HelpRow(478, "원본/보정 비교", "Y (보정 사용 시)", "C");
    }

    void HelpRow(int y, string action, string controller, string keyboard)
    {
        surface.Text(action, 35, y, 302, Body);
        surface.Text(controller, 354, y, 290, Small);
        surface.Text(keyboard, 651, y, 234, Small, right: true);
    }

    static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 999 * 3600) : 0);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    internal static string ProjectionName(Projection projection) => projection.ToString() switch
    {
        "Flat" => "평면",
        "Fisheye" => "어안",
        "Fisheye360" => "어안 360",
        string name => name
    };
    static string MediaError(string error)
    {
        if (error.StartsWith("Media ended at ", StringComparison.Ordinal))
            return "영상이 표시된 길이보다 일찍 끝났습니다.";
        return error.ToLowerInvariant() switch
        {
            "no audio or video data played" or "unrecognized file format" => "재생할 수 있는 영상이나 오디오를 찾지 못했습니다.",
            "file could not be found" or "no such file or directory" => "파일이 이동했거나 삭제되었습니다.",
            "loading failed" or "error running command" => "파일을 읽지 못했습니다. 연결과 접근 권한을 확인하세요.",
            "permission denied" => "파일에 접근할 권한이 없습니다.",
            "unsupported format" or "unsupported video format" => "지원하지 않는 영상 형식입니다.",
            _ => "파일 형식과 접근 권한을 확인하거나 다른 파일을 여세요."
        };
    }
    internal static string LayoutName(Packing layout) => layout switch
    {
        Packing.SBS => "좌우 (SBS)",
        Packing.TB => "상하 (TB)",
        _ => "모노"
    };
}
