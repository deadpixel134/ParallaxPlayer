using System.Drawing;
using System.Windows.Forms;

namespace ParallaxPlayer;

internal sealed class DesktopVideoSettings : Form
{
    readonly ComboBox projection = Choices(), layout = Choices();
    readonly NumericUpDown strength = new() { Minimum=10, Maximum=100, Increment=10, AutoSize=true };
    readonly ComboBox sensitivity = Choices();
    readonly NumericUpDown fov = new() { Minimum=90, Maximum=240, Increment=5, AutoSize=true };
    readonly DesktopToggle swap = new() { Text="좌우 눈 교환", Size=new(218,36) };
    readonly DesktopToggle correction = new() { Text="자동 시차 보정", Size=new(218,36) };
    readonly Label output = new() { AutoSize=true, ForeColor=DesktopTheme.AccentLight, Margin=new(0,12,0,0), Padding=new(12,8,12,8),
        BackColor=DesktopTheme.Active };
    readonly ToolTip tips = new();
    readonly Label lensLabel;
    bool updating;

    internal DesktopVideoSettings(Action<string,string> command, Func<Task<bool>> resetFolderSorts)
    {
        Text="영상 설정";
        Font=PlayerFonts.Create(10.5f);
        BackColor=DesktopTheme.Base;
        ForeColor=DesktopTheme.Text;
        DesktopTheme.EnableDarkCaption(this);
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoSize=true;
        AutoSizeMode=AutoSizeMode.GrowAndShrink;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        MinimizeBox=MaximizeBox=false;
        var grid=new TableLayoutPanel { AutoSize=true, Padding=new Padding(28,22,28,24), ColumnCount=2 };
        grid.ColumnStyles.Add(new(SizeType.AutoSize));
        grid.ColumnStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        void Span(Control control)
        {
            int row=grid.RowCount++;
            grid.Controls.Add(control,0,row);
            grid.SetColumnSpan(control,2);
        }
        Label Field(string name,Control control)
        {
            int row=grid.RowCount++;
            var label=new Label { Text=name, Anchor=AnchorStyles.Left, AutoSize=true, Margin=new(0,6,36,6), ForeColor=DesktopTheme.Muted };
            control.Anchor=AnchorStyles.Left;
            control.Margin=new(0,5,0,5);
            control.AccessibleName=control is DesktopToggle ? control.Text : name;
            grid.Controls.Add(label,0,row);
            grid.Controls.Add(control,1,row);
            return label;
        }
        Label Section(string name) => new() { Text=name, AutoSize=true, Font=new(Font,FontStyle.Bold), ForeColor=DesktopTheme.Text,
            Margin=new Padding(0,17,0,8) };
        Span(new Label { Text="영상 설정", AutoSize=true, Font=new(Font.FontFamily,19,FontStyle.Bold), Margin=new(0,0,0,4) });
        Span(Section("영상 형식"));
        Field("투영 방식",projection);
        Field("스테레오 배치",layout);
        Field("눈 순서",swap);
        lensLabel=Field("어안 화각 (°)",fov);
        Span(Section("입체 보정"));
        Field("스테레오 VR180",correction);
        tips.SetToolTip(correction, "정면 피사체가 겹치도록 왼눈과 오른눈의 영상 전체를 반대 방향으로 회전합니다.");
        tips.SetToolTip(swap, "좌우 눈 또는 앞뒤 렌즈 순서를 바꿉니다.");
        Field("보정 강도 (%)",strength);
        Field("반응 민감도",sensitivity);
        tips.SetToolTip(strength,"낮출수록 양쪽 영상을 움직이는 양이 줄어듭니다.");
        tips.SetToolTip(sensitivity,"낮출수록 작은 깊이 변화는 건너뛰고 천천히 따라갑니다.");
        Span(output);
        Span(Section("탐색기"));
        var reset = new Button { Text="모든 폴더 정렬 초기화", AutoSize=true, Padding=new(8,2,8,2) };
        DesktopTheme.ButtonStyle(reset);
        Field("기본값 · 파일명 오름차순",reset);
        reset.AccessibleName = reset.Text;
        var resetResult = new Label { AutoSize=true, ForeColor=DesktopTheme.Muted, Visible=false };
        Span(resetResult);
        reset.Click += async (_,_) => {
            reset.Enabled=false;
            bool saved = await resetFolderSorts();
            if (IsDisposed) return;
            resetResult.Text=saved ? "파일명 오름차순으로 초기화했습니다." : "저장하지 못했습니다. 다시 시도하세요.";
            resetResult.Visible=true;
            reset.Enabled=true;
        };
        var done=new Button { Text="닫기", Size=new(88,38), Anchor=AnchorStyles.Right, Margin=new(0,20,0,0) };
        DesktopTheme.ButtonStyle(done,true);
        done.Click+=(_,_)=>Close();
        CancelButton=done;
        Span(done);

        DesktopTheme.Field(projection);
        DesktopTheme.Field(layout);
        DesktopTheme.Field(fov);
        DesktopTheme.Field(strength);
        DesktopTheme.Field(sensitivity);
        sensitivity.Items.AddRange(Panel.SensitivityLabels);
        sensitivity.SelectionChangeCommitted+=(_,_)=>command("comfort-sensitivity",sensitivity.SelectedIndex.ToString());
        strength.ValueChanged+=(_,_)=>{ if(!updating) command("comfort-strength",((int)strength.Value).ToString()); };
        projection.Items.AddRange(Enum.GetValues<Projection>().Select(Panel.ProjectionName).Cast<object>().ToArray());
        layout.Items.AddRange(Enum.GetValues<Packing>().Select(Panel.LayoutName).Cast<object>().ToArray());
        projection.SelectionChangeCommitted+=(_,_)=>{
            var value=(Projection)projection.SelectedIndex;
            command("projection",value.ToString());
            if(value==Projection.Fisheye360 && layout.SelectedIndex==(int)Packing.Mono) command("layout","SBS");
        };
        layout.SelectionChangeCommitted+=(_,_)=>{
            if(projection.SelectedIndex==(int)Projection.Fisheye360 && layout.SelectedIndex==(int)Packing.Mono)
                command("projection","Fisheye");
            command("layout",((Packing)layout.SelectedIndex).ToString());
        };
        swap.Click+=(_,_)=>command("swap",swap.Checked?"on":"off");
        correction.Click+=(_,_)=>command("comfort",correction.Checked?"on":"off");
        fov.ValueChanged+=(_,_)=>{ if(!updating) command("fov",Mpv.Seconds((double)fov.Value)); };
    }

    static ComboBox Choices() => new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=218 };

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }

    internal void ShowState(PlayerState state)
    {
        updating=true;
        try
        {
            if (!projection.DroppedDown) projection.SelectedIndex=(int)state.Projection;
            if (!layout.DroppedDown) layout.SelectedIndex=(int)state.Layout;
            swap.Enabled=state.Layout!=Packing.Mono;
            swap.Text=state.Projection==Projection.Fisheye360?"앞뒤 렌즈 교환":"좌우 눈 교환";
            swap.AccessibleName=swap.Text;
            swap.Checked=state.Swap;
            correction.Checked=state.ComfortPreferred;
            if (!strength.Focused) strength.Value=state.ComfortStrength;
            if (!sensitivity.DroppedDown) sensitivity.SelectedIndex=state.ComfortSensitivity;
            fov.Visible=lensLabel.Visible=state.Projection is Projection.Fisheye or Projection.Fisheye360;
            if (!fov.Focused) fov.Value=(decimal)state.FisheyeFov;
            output.Text=Panel.ComfortOutputLabel(state);
        }
        finally { updating=false; }
    }
}
