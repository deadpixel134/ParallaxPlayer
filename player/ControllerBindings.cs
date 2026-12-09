namespace ParallaxPlayer;

internal enum ControlInput { X, Y, LeftGrip, LeftTrigger, LeftUp, LeftDown, LeftLeft, LeftRight, LeftClick,
    A, B, RightGrip, RightTrigger, RightUp, RightDown, RightLeft, RightRight, RightClick }

internal enum ControlAction { None, Play, Panel, Backward, Forward, Louder, Quieter, Mute, Previous,
    Next, Library, ScrollUp, ScrollDown, Recenter, Compare, OpenPanel, CommonBackward, CommonForward, Backward30, Forward30, Backward60, Forward60 }

internal sealed class ControllerBindings
{
    internal static readonly ControlInput[] Inputs = Enum.GetValues<ControlInput>();
    internal static readonly ControlAction[] Actions = [
        ControlAction.None, ControlAction.Play, ControlAction.Panel, ControlAction.Louder, ControlAction.Quieter, ControlAction.Mute,
        ControlAction.Previous, ControlAction.Next, ControlAction.Library, ControlAction.ScrollUp, ControlAction.ScrollDown,
        ControlAction.OpenPanel, ControlAction.Recenter, ControlAction.Compare, ControlAction.CommonBackward, ControlAction.CommonForward,
        ControlAction.Backward, ControlAction.Forward, ControlAction.Backward30, ControlAction.Forward30, ControlAction.Backward60, ControlAction.Forward60
    ];
    internal static readonly string[] Labels = ["기능 없음", "재생·일시정지", "재생바 열기·접기", "뒤로 5초", "앞으로 5초",
        "볼륨 올리기", "볼륨 내리기", "음소거", "이전 영상", "다음 영상", "라이브러리 열기", "목록 위로", "목록 아래로", "정면 재설정", "원본·보정 비교", "재생바 다시 열기",
        "공통 간격 뒤로", "공통 간격 앞으로", "뒤로 30초", "앞으로 30초", "뒤로 1분", "앞으로 1분"];
    internal sealed class Layouts
    {
        public int SeekSeconds { get; set; } = 5;
        public Dictionary<string,string> Playback { get; set; } = new();
        public Dictionary<string,string> Browser { get; set; } = new();
        internal Dictionary<string,string> For(bool browser) => browser ? Browser : Playback;
    }

    readonly LibraryProfileFile<Layouts> file;
    readonly ControlAction[,] resolved = new ControlAction[2, Inputs.Length];
    internal static readonly int[] Intervals = [5, 30, 60];
    internal int SeekSeconds { get; private set; }
    internal static string IntervalLabel(int seconds) => seconds == 60 ? "1분" : $"{seconds}초";

    internal int SeekOffset(ControlAction action) => action switch {
        ControlAction.CommonBackward => -SeekSeconds, ControlAction.CommonForward => SeekSeconds,
        ControlAction.Backward => -5, ControlAction.Forward => 5,
        ControlAction.Backward30 => -30, ControlAction.Forward30 => 30,
        ControlAction.Backward60 => -60, ControlAction.Forward60 => 60,
        _ => 0
    };

    internal string? Error { get; private set; }
    internal ControllerBindings(string profile)
    {
        file = new(Path.Combine(profile, "controller-bindings.json"), () => new());
        Refresh(new());
        try { Refresh(file.Read()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Error = "배치를 읽지 못했습니다."; }
    }

    internal ControlAction Get(bool browser, ControlInput input) => resolved[browser ? 1 : 0, (int)input];

    void Refresh(Layouts layouts)
    {
        SeekSeconds = Intervals.Contains(layouts.SeekSeconds) ? layouts.SeekSeconds : 5;
        foreach (var input in Inputs)
        {
            resolved[0, (int)input] = Resolve(layouts, false, input);
            resolved[1, (int)input] = Resolve(layouts, true, input);
        }
    }
    static ControlAction Resolve(Layouts layouts, bool browser, ControlInput input)
    {
        if (layouts.For(browser)?.TryGetValue(input.ToString(), out var name) == true &&
            Enum.TryParse<ControlAction>(name, out var action) && Enum.IsDefined(action)) return action;
        return input switch {
            ControlInput.A => ControlAction.Play, ControlInput.B => ControlAction.Panel,
            ControlInput.X => ControlAction.Recenter, ControlInput.Y => ControlAction.Compare,
            ControlInput.LeftTrigger or ControlInput.RightTrigger => ControlAction.OpenPanel,
            ControlInput.RightLeft when !browser => ControlAction.CommonBackward,
            ControlInput.RightRight when !browser => ControlAction.CommonForward,
            ControlInput.RightUp when browser => ControlAction.ScrollUp,
            ControlInput.RightDown when browser => ControlAction.ScrollDown,
            _ => ControlAction.None
        };
    }

    internal void SetInterval(int seconds)
    {
        if (!Intervals.Contains(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Update(current => current.SeekSeconds = seconds);
    }

    internal void Save(bool browser, ControlInput input, ControlAction? action) => Update(current => {
        current.Playback ??= new();
        current.Browser ??= new();
        var map = current.For(browser);
        if (action.HasValue) map[input.ToString()] = action.Value.ToString();
        else map.Clear();
    });

    void Update(Action<Layouts> change)
    {
        try
        {
            Refresh(file.Update(current => { change(current); return current; }));
            Error = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Error = "배치를 저장하지 못했습니다."; }
    }
}
