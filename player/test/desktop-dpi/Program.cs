using System.Runtime.InteropServices;
using System.Text.Json;
using ParallaxPlayer;

internal static class DpiCheck
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern unsafe nint SendMessage(nint hwnd, uint msg, nint wp, Rect* lp);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint hwnd, nint dc, uint flags);

    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length!=3) return 2; // video, isolated profile, new evidence directory
        string output=Path.GetFullPath(args[2]);
        Directory.CreateDirectory(output);
        var first=Path.GetFullPath(args[0]);
        var second=Directory.EnumerateFiles(Path.GetDirectoryName(first)!,"*.mp4")
            .First(path=>!StringComparer.OrdinalIgnoreCase.Equals(path,first));
        var validation=Task.Run(async ()=>{
            for(int i=0;i<150;i++)
            {
                await Task.Delay(100);
                var form=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="Parallax Player · PC");
                if(form==null || !form.IsHandleCreated) continue;
                await Task.Delay(1700);
                ListView list=(await form.InvokeAsync(()=>Descendants(form).OfType<ListView>()
                    .Single(v=>v.AccessibleName=="현재 대기열")));
                await form.InvokeAsync(()=>{
                    var files=new DataObject();
                    files.SetData(DataFormats.FileDrop,new[]{first,second});
                    Drop(list,files,DragDropEffects.Copy,new Point(4,30));
                });
                await Task.Delay(550);
                await form.InvokeAsync(()=>{
                    if(list.Items.Count!=2) throw new IOException("The file drop did not add both entries.");
                    var entry=(PlaylistEntry)list.Items[1].Tag!;
                    var target=list.Items[0].Bounds;
                    Drop(list,new DataObject("ParallaxQueueId",entry.Id.ToString()),DragDropEffects.Move,
                        new Point(target.Left+10,target.Top+target.Height/2));
                });
                await Task.Delay(550);
                await form.InvokeAsync(()=>{
                    if(((PlaylistEntry)list.Items[0].Tag!).Path!=second) throw new IOException("Queue drop did not reorder.");
                    var toolbar=form.Controls.OfType<ToolStrip>().Single();
                    var settings=toolbar.Items.OfType<ToolStripDropDownButton>().Single(b=>b.Text=="영상 · 소리");
                    foreach(var (group,item) in new[]{("투영","VR180"),("좌우 · 상하 배치","SBS"),("재생 속도","1.25×"),
                        ("어안 렌즈 화각","190°"),("오디오 트랙",""),("자막 트랙","끄기")})
                    {
                        settings.ShowDropDown();
                        var menu=settings.DropDownItems.OfType<ToolStripMenuItem>().Single(m=>m.Text==group);
                        var choice=item.Length==0 ? menu.DropDownItems.Cast<ToolStripItem>().Last()
                            : menu.DropDownItems.Cast<ToolStripItem>().Single(m=>m.Text==item);
                        choice.PerformClick();
                        settings.HideDropDown();
                    }
                });
                await Task.Delay(350);
                await form.InvokeAsync(()=>Measure(form,output));
                return;
            }
            throw new TimeoutException("The desktop form did not open.");
        });
        var entry=typeof(PlayerSession).Assembly.EntryPoint!;
        int result=(int)entry.Invoke(null,[new[]{"--file",first,"--profile",Path.GetFullPath(args[1]),"--seconds","20",
            "--log",Path.Combine(output,"session.jsonl")}])!;
        validation.GetAwaiter().GetResult();
        return result;
    }
    static IEnumerable<Control> Descendants(Control control) =>
        control.Controls.Cast<Control>().SelectMany(c=>Descendants(c).Prepend(c));
    static void Drop(ListView list,DataObject data,DragDropEffects effect,Point client)
    {
        var at=list.PointToScreen(client);
        var drag=new DragEventArgs(data,0,at.X,at.Y,effect,DragDropEffects.None);
        var target=(IDropTarget)list;
        target.OnDragEnter(drag);
        target.OnDragOver(drag);
        if(drag.Effect!=effect) throw new IOException($"Expected {effect}, got {drag.Effect}");
        target.OnDragDrop(drag);
    }
    static unsafe void Measure(Form form,string output)
    {
        int actual=form.DeviceDpi;
        form.Size=new Size(1440,920);
        var b=form.Bounds;
        Rect suggested=new(){Left=b.Left,Top=b.Top,Right=b.Right,Bottom=b.Bottom};
        // Exercise WinForms' monitor transition in this process. Keep the real monitor scale intact.
        SendMessage(form.Handle,0x02E0,(120<<16)|120,&suggested);
        if(form.DeviceDpi!=120) throw new InvalidOperationException($"Expected 120 DPI, got {form.DeviceDpi}");
        form.PerformLayout();
        var settle = new System.Windows.Forms.Timer { Interval=1800 };
        form.Refresh();
        settle.Tick+=(_,_)=>{
            settle.Stop();
            settle.Dispose();
            using var bitmap=new Bitmap(form.ClientSize.Width,form.ClientSize.Height);
            using(var graphics=Graphics.FromImage(bitmap))
            {
                var dc=graphics.GetHdc();
                try { if(!PrintWindow(form.Handle,dc,3)) throw new IOException("Could not capture the form"); }
                finally { graphics.ReleaseHdc(dc); }
            }
            bitmap.Save(Path.Combine(output,"dpi-125.png"));
            File.WriteAllText(Path.Combine(output,"dpi-125.json"),JsonSerializer.Serialize(new {
                monitorDpi=actual,simulatedWindowDpi=form.DeviceDpi,width=bitmap.Width,height=bitmap.Height,
                fileDropCount=2,reorderVerified=true
            }));
            form.Close();
        };
        settle.Start();
    }
}
