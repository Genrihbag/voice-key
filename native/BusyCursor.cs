using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class BusyCursor : Form
{
    readonly Timer tick=new Timer {Interval=140};
    int angle;
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams
    {
        get {var cp=base.CreateParams;cp.ExStyle|=0x08000000|0x80|0x20|0x80000;return cp;}
    }
    public BusyCursor()
    {
        ShowInTaskbar=false;TopMost=true;DoubleBuffered=true;
        StartPosition=FormStartPosition.Manual;FormBorderStyle=FormBorderStyle.None;
        BackColor=TransparencyKey=Color.Magenta;
        ClientSize=new Size(18,18);
        tick.Tick+=(s,e)=>{
            var pt=Cursor.Position;
            pt.Offset(17,2);
            if(Location!=pt)Location=pt;
            if(!Visible){Show();tick.Interval=40;}
            angle=(angle+24)%360;
            Invalidate();
        };
    }
    public void Set(bool show)
    {
        if(tick.Enabled==show)return;
        tick.Interval=140;
        tick.Enabled=show;
        if(show)
        {
            var pt=Cursor.Position;
            pt.Offset(17,2);
            Location=pt;
        }
        else Hide();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var ring=new Pen(Color.FromArgb(183,220,255),3);
        using var arc=new Pen(Color.FromArgb(0,105,227),3){StartCap=LineCap.Round,EndCap=LineCap.Round};
        e.Graphics.DrawEllipse(ring,3,3,12,12);
        e.Graphics.DrawArc(arc,3,3,12,12,angle,110);
    }
    protected override void Dispose(bool disposing){if(disposing)tick.Dispose();base.Dispose(disposing);}
}
