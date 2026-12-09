using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ParallaxPlayer;

internal static class DesktopTheme
{
    static Color Rgb(uint rgb) => Color.FromArgb(unchecked((int)(0xff000000u | rgb)));
    internal static readonly Color Base = Rgb(PlayerPalette.Canvas);
    internal static readonly Color Rail = Rgb(PlayerPalette.Rail);
    internal static readonly Color Surface = Rgb(PlayerPalette.Panel);
    internal static readonly Color Hover = Rgb(PlayerPalette.Hover);
    internal static readonly Color Rule = Rgb(PlayerPalette.Rule);
    internal static readonly Color Text = Rgb(PlayerPalette.Text);
    internal static readonly Color Muted = Rgb(PlayerPalette.Muted);
    internal static readonly Color Accent = Rgb(PlayerPalette.Accent);
    internal static readonly Color AccentLight = Rgb(PlayerPalette.AccentLight);
    internal static readonly Color Active = Rgb(PlayerPalette.Selection);

    internal static Font Icons(float size) => new("Segoe MDL2 Assets", size);

    internal static GraphicsPath Pill(Rectangle bounds)
    {
        var path = new GraphicsPath();
        int diameter = bounds.Height;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 90, 180);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 180);
        path.CloseFigure();
        return path;
    }

    internal static void ButtonStyle(Button button, bool primary = false)
    {
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = primary ? Accent : Surface;
        button.ForeColor = primary ? Base : Text;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = primary ? DesktopTheme.AccentLight : Hover;
        button.FlatAppearance.MouseDownBackColor = primary ? Accent : Rule;
        button.Cursor = Cursors.Hand;
    }

    internal static void Field(Control field)
    {
        field.BackColor = Surface;
        field.ForeColor = Text;
        if (field is ComboBox combo) combo.FlatStyle = FlatStyle.Flat;
        if (field is TextBox text) text.BorderStyle = BorderStyle.FixedSingle;
    }

    internal static void EnableDarkCaption(Form form)
    {
        form.HandleCreated += (_, _) => {
            int dark = 1;
            DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
        };
    }

    internal static void Prompt(ComboBox combo, string prompt)
    {
        combo.HandleCreated += (_, _) => {
            nint edit = FindWindowExW(combo.Handle, 0, "Edit", null);
            if (edit != 0) SendMessageW(edit, 0x1501, 0, prompt); // EM_SETCUEBANNER
        };
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint FindWindowExW(nint parent, nint after, string type, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint SendMessageW(nint hwnd, uint message, nint param, string text);
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    internal sealed class StripRenderer() : ToolStripProfessionalRenderer(new Palette())
    {
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Muted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is ToolStripMenuItem) e.TextColor = Text;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Rule);
            e.Graphics.DrawLine(pen, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1);
        }

        sealed class Palette : ProfessionalColorTable
        {
            public override Color ToolStripGradientBegin => Rail;
            public override Color ToolStripGradientMiddle => Rail;
            public override Color ToolStripGradientEnd => Rail;
            public override Color ToolStripDropDownBackground => Surface;
            public override Color ImageMarginGradientBegin => Surface;
            public override Color ImageMarginGradientMiddle => Surface;
            public override Color ImageMarginGradientEnd => Surface;
            public override Color MenuItemSelected => Hover;
            public override Color MenuItemSelectedGradientBegin => Hover;
            public override Color MenuItemSelectedGradientEnd => Hover;
            public override Color MenuItemPressedGradientBegin => Hover;
            public override Color MenuItemPressedGradientMiddle => Hover;
            public override Color MenuItemPressedGradientEnd => Hover;
            public override Color ButtonSelectedGradientBegin => Hover;
            public override Color ButtonSelectedGradientMiddle => Hover;
            public override Color ButtonSelectedGradientEnd => Hover;
            public override Color MenuBorder => Rule;
            public override Color MenuItemBorder => Rule;
            public override Color ButtonSelectedBorder => Rule;
            public override Color SeparatorDark => Rule;
            public override Color SeparatorLight => Rule;
        }
    }
}

internal sealed class DesktopPlayButton : Button
{
    internal DesktopPlayButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        BackColor = DesktopTheme.Base;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var shape = DesktopTheme.Pill(bounds);
        bool hover = ClientRectangle.Contains(PointToClient(Cursor.Position));
        var color = Enabled ? (hover ? DesktopTheme.AccentLight : DesktopTheme.Accent) : DesktopTheme.Rule;
        using var fill = new SolidBrush(color);
        e.Graphics.FillPath(fill, shape);
        TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Enabled ? DesktopTheme.Base : DesktopTheme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
        {
            using var outline = new Pen(DesktopTheme.Text, LogicalToDeviceUnits(2));
            e.Graphics.DrawPath(outline, shape);
        }
    }
}

// The native CheckBox supplies keyboard behavior, focus and the accessible checked state.
internal sealed class DesktopToggle : CheckBox
{
    internal DesktopToggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        int Dpi(int n) => LogicalToDeviceUnits(n);
        int width = Dpi(38), height = Dpi(21), left = Dpi(1), top = (Height - height) / 2;
        int radius = Dpi(7), center = Checked ? left + width - height / 2 : left + height / 2;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var track = DesktopTheme.Pill(new Rectangle(left, top, width, height));
        using var fill = new SolidBrush(Checked && Enabled ? DesktopTheme.Accent : DesktopTheme.Rule);
        e.Graphics.FillPath(fill, track);
        using var thumb = new SolidBrush(Checked && Enabled ? DesktopTheme.Base : DesktopTheme.Muted);
        e.Graphics.FillEllipse(thumb, center - radius, Height / 2 - radius, radius * 2, radius * 2);
        var label = new Rectangle(left + width + Dpi(9), 0, Math.Max(0, Width - width - Dpi(10)), Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, label, Enabled ? ForeColor : DesktopTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, DesktopTheme.Accent, BackColor);
    }
}
