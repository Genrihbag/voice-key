using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

internal sealed class CursorStatus : IDisposable
{
    const int GWL_EXSTYLE=-20,WS_EX_NOACTIVATE=0x08000000,WS_EX_TRANSPARENT=0x20;
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd,int index,int value);

    Window window;
    TextBlock label;
    StackPanel signal;
    DispatcherTimer timer;
    bool disposed;

    void Create()
    {
        signal=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        label=new TextBlock {Foreground=Brushes.White,FontSize=12,FontWeight=FontWeights.SemiBold,
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,0,0)};
        var row=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        row.Children.Add(signal);
        row.Children.Add(label);
        window=new Window {WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            AllowsTransparency=true,Background=Brushes.Transparent,Topmost=true,ShowInTaskbar=false,
            ShowActivated=false,Focusable=false,IsHitTestVisible=false,Height=28,FontFamily=new FontFamily("Segoe UI"),
            Content=new Border {CornerRadius=new CornerRadius(14),Child=row,
                Background=new SolidColorBrush(Color.FromArgb(245,76,45,144))}};
        var hwnd=new WindowInteropHelper(window).EnsureHandle();
        SetWindowLong(hwnd,GWL_EXSTYLE,GetWindowLong(hwnd,GWL_EXSTYLE)|WS_EX_NOACTIVATE|WS_EX_TRANSPARENT);
        timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(33)};
        timer.Tick+=(s,e)=>Follow();
    }

    void Follow()
    {
        var point=Forms.Cursor.Position;
        var screen=Forms.Screen.FromPoint(point).WorkingArea;
        var target=PresentationSource.FromVisual(window)?.CompositionTarget;
        if(target==null)return;
        var transform=target.TransformFromDevice;
        var anchor=transform.Transform(new Point(point.X,point.Y));
        var tl=transform.Transform(new Point(screen.Left,screen.Top));
        var br=transform.Transform(new Point(screen.Right,screen.Bottom));
        double x=anchor.X+18,y=anchor.Y+22;
        if(x+window.Width>br.X)x=anchor.X-window.Width-12;
        if(y+window.Height>br.Y)y=anchor.Y-window.Height-12;
        window.Left=Math.Max(tl.X,Math.Min(x,br.X-window.Width));
        window.Top=Math.Max(tl.Y,Math.Min(y,br.Y-window.Height));
    }

    public void Update(bool enabled,bool recording,bool processing)
    {
        if(disposed)return;
        if(!enabled || (!recording && !processing))
        {
            timer?.Stop();
            if(window!=null && window.IsVisible)window.Hide();
            return;
        }
        if(window==null)Create();
        string text=recording?"Запись":"Обработка";
        if(label.Text!=text)
        {
            label.Text=text;
            window.Width=recording?88:108;
            signal.Children.Clear();
            var mint=new SolidColorBrush(Color.FromRgb(116,255,204));
            foreach(int height in recording?new[]{5,11,16,9,5}:new[]{4,4,4})
                signal.Children.Add(new Border {Background=mint,Width=recording?2:4,Height=height,
                    CornerRadius=new CornerRadius(2),Margin=new Thickness(1,0,1,0),VerticalAlignment=VerticalAlignment.Center});
        }
        Follow();
        if(!window.IsVisible)window.Show();
        timer.Start();
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        timer?.Stop();
        window?.Close();
    }
}
