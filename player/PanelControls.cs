using StereoKit;
using static ParallaxPlayer.PanelTone;
using static ParallaxPlayer.PanelType;

namespace ParallaxPlayer;

internal sealed partial class Panel
{
    readonly bool[] heldControls = new bool[ControllerBindings.Inputs.Length];
    bool editBrowser, editRight;
    int selectedInput, triggerScroll;
    static readonly string[] LeftNames = ["X", "Y", "그립", "트리거", "스틱 위", "스틱 아래", "스틱 왼쪽", "스틱 오른쪽", "스틱 클릭"];
    static readonly string[] RightNames = ["A", "B", .. LeftNames[2..]];

    void RunControl(ControlAction action, PlayerSession player, PlayerState state, double now)
    {
        var media = state.Media;
        bool playable = media.Loaded && media.Status != "Error";
        int offset = player.Bindings.SeekOffset(action);
        if (offset != 0)
        {
            if (playable) Skip(player, offset);
            return;
        }
        switch (action)
        {
            case ControlAction.Play when playable: player.Execute("toggle"); break;
            case ControlAction.Panel when playable: player.Execute("panel"); break;
            case ControlAction.Panel when page != Page.Player: Back(player, media); break;
            case ControlAction.OpenPanel when playable && !player.State.PanelVisible && now >= wakeNotBefore: player.Execute("panel", "on"); break;
            case ControlAction.Mute: player.Execute("mute"); break;
            case ControlAction.Louder or ControlAction.Quieter:
                player.Execute("volume", Mpv.Seconds(Math.Clamp(media.Volume + (action == ControlAction.Louder ? 5 : -5), 0, 100))); break;
            case ControlAction.Previous: player.Execute("previous-file"); break;
            case ControlAction.Next: player.Execute("next-file"); break;
            case ControlAction.Library: player.Execute("panel", "on"); OpenBrowser(player, media); break;
            case ControlAction.Recenter: player.Execute("recenter"); break;
            case ControlAction.Compare when CanCorrect(player, state): player.Execute("comfort"); break;
            case ControlAction.ScrollUp: triggerScroll = -1; break;
            case ControlAction.ScrollDown: triggerScroll = 1; break;
        }
    }

    static float Strength(ControlInput key, Controller hand, bool openXR)
    {
        float x = PanelInput.SeekAxis(hand.stick.x, openXR);
        float y = hand.stick.y;
        return key switch {
            ControlInput.A or ControlInput.X => hand.IsX1Pressed ? 1 : 0,
            ControlInput.B or ControlInput.Y => hand.IsX2Pressed ? 1 : 0,
            ControlInput.LeftClick or ControlInput.RightClick => hand.IsStickClicked ? 1 : 0,
            ControlInput.LeftGrip or ControlInput.RightGrip => hand.grip,
            ControlInput.LeftUp or ControlInput.RightUp when Math.Abs(y) > Math.Abs(x) => Math.Max(0, y),
            ControlInput.LeftDown or ControlInput.RightDown when Math.Abs(y) > Math.Abs(x) => Math.Max(0, -y),
            ControlInput.LeftLeft or ControlInput.RightLeft when Math.Abs(x) >= Math.Abs(y) => Math.Max(0, -x),
            ControlInput.LeftRight or ControlInput.RightRight when Math.Abs(x) >= Math.Abs(y) => Math.Max(0, x),
            _ => 0
        };
    }

    void Controls(ControllerBindings bindings)
    {
        SettingsHeader();
        surface.Choice("layout-play", "재생용", 35, 178, 150, 48, () => editBrowser = false, !editBrowser);
        surface.Choice("layout-browse", "탐색용", 195, 178, 150, 48, () => editBrowser = true, editBrowser);
        surface.Text("공통 이동 간격", 375, 202, 188, Small);
        for (int i = 0; i < ControllerBindings.Intervals.Length; i++)
        {
            int seconds = ControllerBindings.Intervals[i];
            surface.Choice($"interval-{seconds}", ControllerBindings.IntervalLabel(seconds), 570 + i * 109, 178, 100, 48,
                () => bindings.SetInterval(seconds), bindings.SeekSeconds == seconds);
        }
        surface.Button("layout-default", "이 배치 초기화", 914, 178, 271, 48, () => bindings.Save(editBrowser, default, null));
        surface.Choice("hand-left", "왼손", 35, 242, 205, 47, () => editRight = false, !editRight);
        surface.Choice("hand-right", "오른손", 250, 242, 205, 47, () => editRight = true, editRight);
        var names = editRight ? RightNames : LeftNames;
        var first = editRight ? (int)ControlInput.A : (int)ControlInput.X;
        for (int i = 0; i < names.Length; i++)
        {
            int row = i;
            var key = (ControlInput)(first + row);
            surface.Row($"bind-{key}", names[row], ControllerBindings.Labels[(int)bindings.Get(editBrowser,key)],
                35, 302 + row * 47, 420, 43, () => selectedInput = row, selectedInput == row, detailWidth: 230);
        }
        var selected = (ControlInput)(first + selectedInput);
        surface.Text($"{(editRight ? "오른손" : "왼손")} {names[selectedInput]}에 배정할 기능", 495, 266, 690, Section);
        for (int i = 0; i < ControllerBindings.Actions.Length; i++)
        {
            var action = ControllerBindings.Actions[i];
            surface.Choice($"action-{action}", ControllerBindings.Labels[(int)action], 495 + i % 3 * 232, 302 + i / 3 * 51,
                224, 46, () => bindings.Save(editBrowser, selected, action), bindings.Get(editBrowser, selected) == action);
        }
        if (bindings.Error is {} error) surface.Text(error, 495, 730, 675, Small, warning: true);
    }
}
