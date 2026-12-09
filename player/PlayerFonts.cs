using System.Drawing;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ParallaxPlayer;

internal static class PlayerFonts
{
    internal static readonly string Regular = FontPath("Regular");
    internal static readonly string Bold = FontPath("Bold");
    static string FontPath(string weight) =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", $"Pretendard-{weight}.ttf");

    // Native WinForms controls use GDI, while custom painting also uses GDI+.
    // Keep both private registrations alive for the process lifetime.
    static readonly Lazy<PrivateFontCollection> faces = new(() =>
    {
        var collection = new PrivateFontCollection();
        foreach (string path in new[] { Regular, Bold })
        {
            if (!File.Exists(path)) continue;
            AddFontResourceExW(path, 0x10, 0);
            collection.AddFontFile(path);
        }
        return collection;
    });
    static readonly Lazy<FontFamily> family = new(() =>
        faces.Value.Families.FirstOrDefault(face => face.Name == "Pretendard") ?? new FontFamily("Malgun Gothic"));

    internal static Font Create(float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point) =>
        new(family.Value, size, style, unit);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int AddFontResourceExW(string path, uint flags, nint reserved);
}
