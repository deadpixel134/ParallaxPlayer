using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using StereoKit;

namespace ParallaxPlayer;

internal sealed record DesktopState(PlayerState Player, string File, bool RetryVr, bool Seeking, LibrarySnapshot Library,
    Guid? Playing, IReadOnlyList<PlaylistEntry> Queue, IReadOnlyList<string> Saved, string? PlaylistError,
    IReadOnlyList<string> Favorites);

internal sealed class DesktopHost : IDisposable
{
    readonly PlayerSession session;
    readonly Action<string,object> log;
    readonly ConcurrentQueue<Action<PlayerSession>> commands = new();
    readonly Thread ui;
    readonly EventWaitHandle? restore;
    volatile DesktopWindow? window;
    volatile DesktopState? snapshot;
    volatile bool disposing;
    nint previewWindow;
    DesktopPreview? preview;
    double nextState, nextPreview, workMs, peakMs;
    long presented, skipped;
    readonly long[] cpuHistogram = new long[501];
    double setupMs;
    bool visible;
    volatile string? previewError;

    internal DesktopState? Snapshot => snapshot;
    internal string? PreviewError => previewError;
    internal static EventWaitHandle RestoreSignal(string profile, out bool primary)
    {
        string key = (AppContext.BaseDirectory + "|" + Path.GetFullPath(profile)).ToUpperInvariant();
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return new(false, EventResetMode.AutoReset, @"Local\ParallaxPC-" + Convert.ToHexString(hash), out primary);
    }
    internal DesktopHost(PlayerSession session, Action<string,object> log, EventWaitHandle? restore, string profile)
    {
        this.session = session;
        this.log = log;
        this.restore = restore;
        ui = new Thread(() => {
            Application.EnableVisualStyles();
            using var form = new DesktopWindow(this,profile);
            window = form;
            if (!disposing) Application.Run(form);
        }) { IsBackground = true, Name = "Parallax PC controls" };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
    }

    internal Task Run(Func<PlayerSession,Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        commands.Enqueue(async player => {
            try { await action(player).ConfigureAwait(false); completion.TrySetResult(); }
            catch (Exception e) { completion.TrySetException(e); }
        });
        return completion.Task;
    }

    internal Task Run(Action<PlayerSession> action) => Run(player => { action(player); return Task.CompletedTask; });
    internal void ProcessCommands()
    {
        while (commands.TryDequeue(out var action)) action(session);
    }

    internal void SetPreview(nint hwnd) => Interlocked.Exchange(ref previewWindow, hwnd);
    internal void ReportRecycle(IReadOnlyList<RecycleResult> results) => log("desktop-recycle",new {results});
    internal void Step(double now)
    {
        if (now >= nextState)
        {
            if (window is { IsHandleCreated: true, IsDisposed: false } form && restore?.WaitOne(0)==true)
                form.BeginInvoke(form.RestoreDesktop);
            var lib = session.Library;
            snapshot = new(session.State, session.CurrentFile, session.CanRetryVR, session.Seeking, lib.Snapshot,
                session.CurrentQueueId, lib.Playlists.Current, lib.Playlists.Saved, session.QueuePlaybackError ?? lib.Playlists.Error,session.History.FavoriteFolders);
            nextState = now + .1;
        }
        nint hwnd = Volatile.Read(ref previewWindow);
        if(visible!=(hwnd!=0))
        {
            visible=hwnd!=0;
            log("desktop-visibility",new {visible,presented,position=session.State.Media.Position});
        }
        if (hwnd == 0 || now < nextPreview || previewError != null) return;
        nextPreview = now + 1d/30;
        long start = Stopwatch.GetTimestamp();
        try
        {
            if(preview==null)
            {
                preview = new DesktopPreview(hwnd);
                setupMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                start = Stopwatch.GetTimestamp();
            }
            if (preview.Draw(session)) presented++; else skipped++;
        }
        catch (Exception ex)
        {
            previewError = "미리보기를 표시할 수 없습니다. " + ex.Message;
            log("desktop-preview-error", new { error = ex.ToString() });
        }
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        workMs += ms;
        peakMs = Math.Max(peakMs, ms);
        cpuHistogram[Math.Min(cpuHistogram.Length-1,(int)Math.Ceiling(ms*10))]++;
    }

    public void Dispose()
    {
        disposing = true;
        preview?.Dispose();
        if (window is { IsHandleCreated: true, IsDisposed: false } w)
            w.BeginInvoke(w.Finish);
        ui.Join(TimeSpan.FromSeconds(3));
        long tail=(long)Math.Ceiling(cpuHistogram.Sum()*.95);
        int bin=0;
        while(bin<cpuHistogram.Length-1 && (tail-=cpuHistogram[bin])>0) bin++;
        log("desktop-preview", new { presented, skipped, width = DesktopPreview.Width,
            height = DesktopPreview.Height, setupMs, workMs, peakMs, cpuP95Ms=bin/10.0, error = previewError });
    }

    // Only examine windows belonging to the current StereoKit thread. Its
    // simulator HWND remains alive to receive engine messages during fallback.
    internal static void HideEngineWindow() => EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) => {
        var name = new StringBuilder(128);
        GetClassName(hwnd, name, name.Capacity);
        if (name.ToString() == "Parallax Player") ShowWindow(hwnd, 0);
        return true;
    }, 0);
    delegate bool WindowCallback(nint hwnd, nint parameter);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread, WindowCallback callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int command);
}
