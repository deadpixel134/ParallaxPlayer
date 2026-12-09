using StereoKit;

namespace ParallaxPlayer;

internal readonly record struct PanelInput(
    Ray? RightRay = null, Ray? LeftRay = null, Ray? MouseRay = null,
    float RightTrigger = 0, float LeftTrigger = 0, bool MouseClick = false,
    float Stick = 0, bool Panel = false, bool Play = false, bool Recenter = false,
    bool Compare = false, bool Back = false, int Seek = 0, int FocusMove = 0, bool Activate = false, bool Menu = false,
    bool MouseHeld = false, float LibraryY = 0, int LibraryPage = 0, Controller? Right = null, Controller? Left = null)
{
    public static PanelInput Read()
    {
        var right = Input.Controller(Handed.Right);
        var left = Input.Controller(Handed.Left);
        bool rightTracked = right.IsTracked;
        bool leftTracked = left.IsTracked;
        bool xr = Backend.XRType == BackendXRType.OpenXR;
        bool desktop = !xr && Input.Mouse.available;
        var rightHand = !rightTracked && xr ? HandPointer(Handed.Right, InputSource.HandRight) : default;
        var leftHand = !leftTracked && xr ? HandPointer(Handed.Left, InputSource.HandLeft) : default;
        return new(
            rightTracked ? right.aim.Ray : rightHand.Ray,
            leftTracked ? left.aim.Ray : leftHand.Ray,
            desktop ? Input.Mouse.Ray : null,
            rightTracked ? right.trigger : rightHand.Pinch,
            leftTracked ? left.trigger : leftHand.Pinch,
            desktop && Down(Key.MouseLeft),
            0,
            Down(Key.Tab),
            Down(Key.Space),
            Down(Key.R),
            Down(Key.C),
            Down(Key.Esc), Axis(Key.Left, Key.Right), Axis(Key.Up, Key.Down), Down(Key.Return),
            Input.ControllerMenuButton.IsJustActive(), desktop && Input.Key(Key.MouseLeft).IsActive(),
            0,
            Axis(Key.PageUp, Key.PageDown), rightTracked ? right : null, leftTracked ? left : null);
    }

    static (Ray? Ray, float Pinch) HandPointer(Handed hand, InputSource source)
    {
        if (Input.HandSource(hand) != HandSource.Articulated || Input.PointerCount(source) == 0)
            return default;
        var pointer = Input.Pointer(0, source);
        return pointer.tracked.IsActive() ? (pointer.ray, Input.Hand(hand).IsPinched ? 1 : 0) : default;
    }

    // StereoKit 0.3.11 negates OpenXR's thumbstick X before exposing Controller.stick.
    internal static float SeekAxis(float stickX, bool openXR) => openXR ? -stickX : stickX;

    static bool Down(Key key) => Input.Key(key).IsJustActive();
    static int Axis(Key negative, Key positive) => Down(positive) ? 1 : Down(negative) ? -1 : 0;
}
