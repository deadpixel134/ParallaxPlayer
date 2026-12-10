using System.Globalization;
using System.Runtime.InteropServices;

namespace ParallaxPlayer;

internal static unsafe class Mpv
{
    #if ANDROID
    internal const string Dll = "mpv";
#else
    internal const string Dll = "libmpv-2";
#endif
    [StructLayout(LayoutKind.Sequential)] internal struct Param(int type, void* data)
    {
        public int Type = type;
        public void* Data = data;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Event { public int Id, Error; public ulong Tag; public nint Data; }
    [StructLayout(LayoutKind.Sequential)] internal struct Frame { public ulong Flags; public long TargetUs; }
    [DllImport(Dll)] internal static extern nint mpv_create();
    [DllImport(Dll)] internal static extern int mpv_initialize(nint core);
    [DllImport(Dll)] internal static extern void mpv_terminate_destroy(nint core);
    [DllImport(Dll)] internal static extern int mpv_set_option_string(nint core,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll)] internal static extern int mpv_set_property_string(nint core,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll)] private static extern nint mpv_get_property_string(nint core, [MarshalAs(UnmanagedType.LPUTF8Str)] string key);
    [DllImport(Dll)] private static extern int mpv_get_property(nint core, [MarshalAs(UnmanagedType.LPUTF8Str)] string key,int format, void* output);
    [DllImport(Dll)] internal static extern Event* mpv_wait_event(nint core, double timeout);
    [DllImport(Dll)] internal static extern int mpv_observe_property(nint core,ulong tag,[MarshalAs(UnmanagedType.LPUTF8Str)] string name,int format);
    [DllImport(Dll)] private static extern int mpv_command(nint core, nint* args);
    [DllImport(Dll)] internal static extern void mpv_free(nint ptr);
    [DllImport(Dll)] private static extern nint mpv_error_string(int code);
    [DllImport(Dll)] internal static extern int mpv_render_context_create(out nint renderer, nint core, Param* parameters);
    [DllImport(Dll)] internal static extern void mpv_render_context_free(nint renderer);
    [DllImport(Dll)] internal static extern ulong mpv_render_context_update(nint renderer);
    [DllImport(Dll)] internal static extern void mpv_render_context_set_update_callback(nint renderer, nint callback, nint data);
    [DllImport(Dll)] internal static extern int mpv_render_context_render(nint renderer, Param* parameters);
    [DllImport(Dll)] internal static extern int mpv_render_context_get_info(nint renderer, Param parameter);
    internal static string Error(int code) => Marshal.PtrToStringUTF8(mpv_error_string(code)) ?? code.ToString();
    internal static void Check(int code) { if (code < 0) throw new InvalidOperationException(Error(code)); }
    internal static string Get(nint core, string property)
    {
        var p = mpv_get_property_string(core, property);
        try { return Marshal.PtrToStringUTF8(p) ?? ""; }
        finally { mpv_free(p); }
    }
    internal static double Number(nint core, string property, double fallback = 0)
    {
        double output;
        return mpv_get_property(core, property, 5, &output) >= 0 && double.IsFinite(output) ? output : fallback;
    }
    internal static void Command(nint core, params string[] words)
    {
#if ANDROID
        if(words.Length>1 && words[0]=="loadfile") words[1]=HeadsetSources.PlaybackPath(words[1]);
#endif
        nint* args = stackalloc nint[words.Length + 1];
        args[words.Length] = 0;
        for (int i = 0; i < words.Length; i++) args[i] = Marshal.StringToCoTaskMemUTF8(words[i]);
        try { Check(mpv_command(core, args)); }
        finally { for (int i = 0; i < words.Length; i++) Marshal.FreeCoTaskMem(args[i]); }
    }
    internal static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
