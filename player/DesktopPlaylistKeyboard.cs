using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ParallaxPlayer;

internal sealed class DesktopPlaylistKeyboard : Form
{
    readonly TextBox name;
    readonly Button language, shift;
    readonly List<(Button Button,int Row,int Column)> letters = [];
    bool korean = true, shifted;
    string strokes = "";
    int compositionStart;
    internal string PlaylistName => name.Text;

    internal DesktopPlaylistKeyboard(string initial,int limit)
    {
        Text = "재생목록 이름";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = DesktopTheme.Base;
        ForeColor = DesktopTheme.Text;
        var layout = new TableLayoutPanel { AutoSize=true, Padding=new Padding(10), ColumnCount=10, RowCount=6 };
        Controls.Add(layout);
        name = new TextBox { Text=initial, MaxLength=limit, Dock=DockStyle.Fill, AccessibleName="재생목록 이름" };
        DesktopTheme.Field(name);
        layout.Controls.Add(name,0,0);
        layout.SetColumnSpan(name,10);
        name.TextChanged += (_,_) => strokes="";
        name.KeyDown += (_,_) => strokes="";
        name.MouseDown += (_,_) => strokes="";

        var rows = HangulComposer.KeyRows(korean,shifted);
        for (int row=0; row<rows.Length; row++)
        for (int column=0; column<rows[row].Length; column++)
        {
            var button = Key(rows[row][column].ToString(),column,row+1,1);
            bool letter = row>0;
            button.Click += (_,_) => TypeKey(button.Text,korean && letter);
            letters.Add((button,row,column));
        }
        language=Key("영문",0,5,1);
        language.Click += (_,_) => { strokes=""; korean=!korean; shifted=false; RefreshKeys(); };
        shift=Key("쌍자음 · ㅒㅖ",1,5,2);
        shift.Click += (_,_) => { shifted=!shifted; RefreshKeys(); };
        Key("띄어쓰기",3,5,2).Click += (_,_) => TypeKey(" ",false);
        Key("지우기",5,5,1).Click += (_,_) => Backspace();
        var cancel=Key("취소",6,5,2);
        cancel.DialogResult=DialogResult.Cancel;
        CancelButton=cancel;
        var accept=Key("입력 완료",8,5,2);
        accept.DialogResult=DialogResult.OK;
        AcceptButton=accept;
        Shown += (_,_) => { name.Focus(); name.SelectAll(); };

        Button Key(string label,int x,int y,int span)
        {
            var button = new Button { Text=label, Width=48, Height=35, Dock=DockStyle.Fill,
                BackColor=DesktopTheme.Surface, ForeColor=DesktopTheme.Text, FlatStyle=FlatStyle.Flat };
            layout.Controls.Add(button,x,y);
            layout.SetColumnSpan(button,span);
            return button;
        }
    }

    void RefreshKeys()
    {
        var rows=HangulComposer.KeyRows(korean,shifted);
        foreach (var (button,row,column) in letters) button.Text=rows[row][column].ToString();
        language.Text=korean ? "영문" : "한글";
        shift.Enabled=korean;
        shift.BackColor=shifted ? DesktopTheme.Accent : DesktopTheme.Surface;
    }

    void TypeKey(string key,bool compose)
    {
        string next=compose ? strokes+key : "";
        string replacement=compose ? HangulComposer.Compose(next) : key;
        int start=name.SelectionStart, count=name.SelectionLength;
        if (compose && strokes.Length>0)
        {
            start=compositionStart;
            count=HangulComposer.Compose(strokes).Length;
        }
        if (name.TextLength-count+replacement.Length>name.MaxLength) return;
        name.Select(start,count);
        name.SelectedText=replacement;
        name.Select(start+replacement.Length,0);
        compositionStart=start;
        strokes=next;
        name.Focus();
        if (shifted) { shifted=false; RefreshKeys(); }
    }

    void Backspace()
    {
        if (strokes.Length>0)
        {
            string next=strokes[..^1];
            string replacement=HangulComposer.Compose(next);
            name.Select(compositionStart,HangulComposer.Compose(strokes).Length);
            name.SelectedText=replacement;
            name.Select(compositionStart+replacement.Length,0);
            strokes=next;
        }
        else
        {
            int end=name.SelectionStart;
            if (name.SelectionLength==0 && end>0)
            {
                int start=StringInfo.ParseCombiningCharacters(name.Text[..end])[^1];
                name.Select(start,end-start);
            }
            name.SelectedText="";
        }
        name.Focus();
    }
}
