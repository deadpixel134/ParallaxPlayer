using System.Drawing;
using System.Windows.Forms;

namespace ParallaxPlayer;

internal sealed class DesktopMediaList : ListView
{
    readonly record struct ThumbnailKey(string Path, DateTime Modified);
    readonly Dictionary<ThumbnailKey, Bitmap?> thumbnails = [];
    readonly Queue<ThumbnailKey> completed = [];
    bool loading;
    const TextFormatFlags AlignText = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    internal DesktopMediaList()
    {
        BackColor = DesktopTheme.Base;
        ForeColor = DesktopTheme.Text;
        BorderStyle = BorderStyle.None;
        OwnerDraw = true;
        DoubleBuffered = true;
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using var fill = new SolidBrush(DesktopTheme.Surface);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var text = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(10), 0);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", Font, text, DesktopTheme.Muted, AlignText);
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        if (e.Item is not {} item || e.SubItem is not {} subItem) return;
        var bounds = e.Bounds;
        using var fill = new SolidBrush(item.Selected ? DesktopTheme.Hover : item.BackColor);
        e.Graphics.FillRectangle(fill, bounds);
        using var line = new Pen(DesktopTheme.Surface);
        e.Graphics.DrawLine(line, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
        int inset = LogicalToDeviceUnits(10);
        var textBounds = Rectangle.Inflate(bounds, -inset, 0);
        string text = subItem.Text;
        if (e.ColumnIndex == 0 && item.Tag is LibraryEntry entry)
        {
            int width = LogicalToDeviceUnits(46), height = LogicalToDeviceUnits(30);
            var tile = new Rectangle(textBounds.X, bounds.Top + (bounds.Height - height) / 2, width, height);
            DrawTile(e.Graphics, tile, entry);
            textBounds.X += width + inset;
            textBounds.Width -= width + inset;
            text = DesktopWindow.ShortName(text, textBounds.Width, Font);
        }
        if (textBounds.Width > 0)
        {
            Color color = e.ColumnIndex == 1 && item.Tag is LibraryEntry ? DesktopTheme.Muted : item.ForeColor;
            TextRenderer.DrawText(e.Graphics, text, Font, textBounds, color, AlignText);
        }
        if (item.Focused && Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -1, -1), DesktopTheme.Accent, item.BackColor);
    }

    void DrawTile(Graphics graphics, Rectangle tile, LibraryEntry entry)
    {
        if (entry.IsDirectory)
        {
            using var folder = new SolidBrush(DesktopTheme.Accent);
            var body = Rectangle.Inflate(tile, -LogicalToDeviceUnits(6), -LogicalToDeviceUnits(4));
            int tab = LogicalToDeviceUnits(3);
            graphics.FillRectangle(folder, body.X, body.Y, body.Width / 2, tab);
            graphics.FillRectangle(folder, body.X, body.Y + tab, body.Width, body.Height - tab);
            return;
        }

        var key = new ThumbnailKey(entry.Path, entry.ModifiedUtc);
        if (thumbnails.TryGetValue(key, out var image))
        {
            if (image != null)
            {
                graphics.DrawImage(image, tile);
                return;
            }
        }
        else if (!loading) LoadThumbnail(key);

        using var tint = new SolidBrush(DesktopTheme.Surface);
        graphics.FillRectangle(tint, tile);
        int width = LogicalToDeviceUnits(9), height = LogicalToDeviceUnits(10);
        int x = tile.Left + (tile.Width - width) / 2, y = tile.Top + (tile.Height - height) / 2;
        using var play = new SolidBrush(DesktopTheme.Muted);
        graphics.FillPolygon(play, [new Point(x,y), new Point(x+width,y+height/2), new Point(x,y+height)]);
    }

    async void LoadThumbnail(ThumbnailKey key)
    {
        loading = true;
        var png = await Task.Run(() => LibraryThumbnails.Read(key.Path));
        loading = false;
        if (IsDisposed || Disposing) return;

        Bitmap? image = null;
        if (png != null)
        {
            using var data = new MemoryStream(png);
            using var decoded = Image.FromStream(data);
            image = new Bitmap(decoded);
        }
        if (completed.Count >= 96)
        {
            thumbnails.Remove(completed.Dequeue(), out var evicted);
            evicted?.Dispose();
        }
        completed.Enqueue(key);
        thumbnails[key] = image;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var image in thumbnails.Values) image?.Dispose();
            thumbnails.Clear();
        }
        base.Dispose(disposing);
    }
}
