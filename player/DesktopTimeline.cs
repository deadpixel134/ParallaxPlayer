using System.Drawing;
using System.Windows.Forms;

namespace ParallaxPlayer;

internal sealed class DesktopTimeline : Control
{
    double position, duration;
    internal bool Dragging { get; private set; }
    internal double ShownPosition => position;
    internal event Action<double>? Seek;
    internal event Action? PreviewChanged;

    internal DesktopTimeline()
    {
        SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        AccessibleName = "재생 위치";
        AccessibleRole = AccessibleRole.Slider;
        TabStop = true;
        Cursor = Cursors.Hand;
        Height = 40;
    }
    internal void UpdateTime(double time, double length)
    {
        duration = length;
        if (!Dragging) position = time;
        Enabled = length > 0;
        Invalidate();
    }
    int PadX => LogicalToDeviceUnits(12);
    int Span => Math.Max(1, Width - PadX * 2);
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int middle = Height / 2, thick = LogicalToDeviceUnits(4), thumb = LogicalToDeviceUnits(12);
        int x = PadX + (int)(Span * Math.Clamp(duration > 0 ? position / duration : 0, 0, 1));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(Enabled ? DesktopTheme.Accent : DesktopTheme.Muted);
        using var track = new SolidBrush(DesktopTheme.Rule);
        e.Graphics.FillRectangle(track, PadX, middle-thick/2, Span, thick);
        e.Graphics.FillRectangle(fill, PadX, middle-thick/2, x-PadX, thick);
        e.Graphics.FillEllipse(fill, x-thumb/2, middle-thumb/2, thumb, thumb);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, DesktopTheme.Accent, BackColor);
    }
    void PositionAt(int x)
    {
        position = duration * Math.Clamp((double)(x - PadX) / Span, 0, 1);
        Invalidate();
        PreviewChanged?.Invoke();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || duration <= 0) return;
        Focus(); Dragging = true; Capture = true; PositionAt(e.X);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Dragging) PositionAt(e.X);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!Dragging || e.Button != MouseButtons.Left) return;
        PositionAt(e.X); Dragging = false; Capture = false; Seek?.Invoke(position);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) Dragging = false;
    }
    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double dest = e.KeyCode switch {
            Keys.Left => position - 5, Keys.Right => position + 5, Keys.Home => 0, Keys.End => duration, _ => double.NaN
        };
        if (double.IsNaN(dest)) return;
        e.Handled = true; Seek?.Invoke(Math.Clamp(dest, 0, duration));
    }
}
