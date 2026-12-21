using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class Indicator : Form
{
    string label;
    Color accent;
    Rectangle area;
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp=base.CreateParams;
            // No activation, taskbar entry, or mouse interception.
            cp.ExStyle|=0x08000000|0x80|0x20|0x80000;
            return cp;
        }
    }

    public Indicator()
    {
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        ShowInTaskbar=false;
        TopMost=true;
        DoubleBuffered=true;
        Opacity=0.96;
        BackColor=Color.FromArgb(25,25,46);
        Font=new Font("Segoe UI",9,FontStyle.Bold);
    }

    public void UpdateBadge(string value,Color color)
    {
        if(Visible && label==value && accent==color)return;
        if(value!=label || accent!=color)
        {
            label=value;accent=color;
            var size=TextRenderer.MeasureText(label,Font);
            int h=size.Height+10;
            if(ClientSize.Width<size.Width+32 || ClientSize.Height!=h)
            {
                ClientSize=new Size(Math.Max(195,size.Width+32),h);
                using var path=new GraphicsPath();
                path.AddArc(0,0,h,h,90,180);
                path.AddArc(Width-h,0,h,h,270,180);
                path.CloseFigure();
                Region=new Region(path);
            }
            Invalidate();
        }
        if(!Visible)area=Screen.FromPoint(Cursor.Position).WorkingArea;
        var position=new Point(area.Left+(area.Width-Width)/2,area.Bottom-Height-18);
        if(Location!=position)Location=position;
        if(!Visible)Show();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var brush=new SolidBrush(accent);
        e.Graphics.FillEllipse(brush,10,Height/2-4,8,8);
        TextRenderer.DrawText(e.Graphics,label,Font,new Rectangle(21,0,Width-24,Height),Color.White,
            TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
    }
}
