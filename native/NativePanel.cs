using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms=System.Windows.Forms;

internal sealed partial class NativePanel : IDisposable
{
    readonly Func<Settings> read;
    readonly Action<Settings> apply;
    readonly Func<string> status;
    readonly string[] pages={"Home","Models","Controls","Words","Api","About"};
    readonly string[] backends={"auto","cuda","cpu"},outputs={"paste","shift","type"};
    Window window;
    Window flyout;
    DispatcherTimer timer;
    readonly CancellationTokenSource lifetime=new CancellationTokenSource();
    bool closing;
    T Get<T>(string id) where T:class => (T)window.FindName(id);
    ComboBox Combo(string id)=>Get<ComboBox>(id);
    CheckBox Switch(string id)=>Get<CheckBox>(id);
    TextBox Input(string id)=>Get<TextBox>(id);
    void Label(string id,string value)=>Get<TextBlock>(id).Text=value;
    readonly Hotkey hotkey;
    int key;
    bool listening;
    bool WantsCuda=>Combo("Backend").SelectedIndex!=2 && Packages.Nvidia;
    public NativePanel(Hotkey hotkey,Func<Settings> read,Action<Settings> apply,Func<string> status)
    {this.hotkey=hotkey;this.read=read;this.apply=apply;this.status=status;}
    void EndCapture()
    {
        if(!listening)return;
        hotkey.Listen(null);
        listening=false;
        Get<Button>("Key").Content=Hotkey.Describe(key);
    }

    public void Open()
    {
        if(window==null)Create();
        window.Show();
        if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
        window.Activate();
    }

    void Create()
    {
        using var stream=typeof(NativePanel).Assembly.GetManifestResourceStream("panel");
        window=(Window)XamlReader.Load(stream);
        using var fields=typeof(NativePanel).Assembly.GetManifestResourceStream("fields");
        window.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(fields));
        window.Icon=Logo();
        Get<Image>("Brand").Source=window.Icon;
        Get<Button>("Minimize").Click+=(s,e)=>SystemCommands.MinimizeWindow(window);
        Get<Button>("Maximize").Click+=(s,e)=>{
            if(window.WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(window);
            else SystemCommands.MaximizeWindow(window);
        };
        Get<Button>("HideApp").Click+=(s,e)=>window.Close();
        window.StateChanged+=(s,e)=>{
            bool max=window.WindowState==WindowState.Maximized;
            ((FrameworkElement)window.Content).Margin=new Thickness(max?8:0);
            Get<System.Windows.Shapes.Path>("SizeGlyph").Data=Geometry.Parse(max?"M1,3 H9 V11 H1 Z M3,3 V1 H11 V9 H9":"M1,1 H11 V11 H1 Z");
            System.Windows.Automation.AutomationProperties.SetName(Get<Button>("Maximize"),max?"Восстановить":"Развернуть");
        };
        ElementHost.EnableModelessKeyboardInterop(window);
        window.Closing+=(s,e)=>{if(!closing){e.Cancel=true;window.Hide();}};
        window.IsVisibleChanged+=(s,e)=>{if(timer!=null)timer.IsEnabled=window.IsVisible;};
        var cfg=read();
        var local=cfg.profiles["Локально"];
        foreach(var page in pages)
            Get<RadioButton>(page+"Tab").Checked+=(s,e)=>Page(page);
        key=cfg.key;
        var shortcut=Get<Button>("Key");
        shortcut.Content=Hotkey.Describe(key);
        shortcut.Click+=(s,e)=>{
            if(listening){EndCapture();return;}
            listening=hotkey.Listen(value=>{key=value;EndCapture();});
            if(listening)shortcut.Content="Нажмите клавиши…";
            else Label("Feedback","Завершите запись и отпустите клавиши.");
        };
        shortcut.LostKeyboardFocus+=(s,e)=>EndCapture();
        window.Deactivated+=(s,e)=>EndCapture();
        foreach(var device in Microphone.Devices())
            Combo("Mic").Items.Add(new ComboBoxItem {Content=device.Value,Tag=device.Key});
        Combo("Mic").SelectedValuePath="Tag";
        Combo("Mic").SelectedValue=cfg.device.ToString();
        if(Combo("Mic").SelectedIndex<0)Combo("Mic").SelectedValue="-1";
        Combo("Output").SelectedIndex=Array.IndexOf(outputs,cfg.output);
        Combo("Mode").SelectedIndex=local.protocol=="ws"?0:1;
        Combo("Backend").SelectedIndex=Math.Max(0,Array.IndexOf(backends,local.acceleration));
        Combo("GestureMode").SelectedIndex=cfg.hold?0:1;
        Switch("Sound").IsChecked=cfg.sounds;
        Input("Dictionary").Text=local.dictionary;
        InitCatalog();
        InitUpdates();
        Get<Button>("Import").Click+=(s,e)=>Import();
        Switch("Remote").IsChecked=cfg.current=="API";
        if(cfg.profiles.TryGetValue("API",out var api))
        {
            Input("Url").Text=api.url;
            Input("RemoteModel").Text=api.model;
        }
        Get<Button>("Forget").Click+=(s,e)=>ForgetKey();
        Input("Url").TextChanged+=(s,e)=>KeyState();
        Switch("Remote").Click+=(s,e)=>RemoteFields();
        KeyState();
        RemoteFields();
        Combo("Backend").SelectionChanged+=(s,e)=>Models();
        Get<Button>("Save").Click+=(s,e)=>Save();
        Get<Button>("Clear").Click+=(s,e)=>{Input("Test").Clear();Input("Test").Focus();};
        timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(600)};
        timer.Tick+=(s,e)=>State();
        Refresh();State();
        Page(Packages.Ready(cfg.Active())?"Home":"Models");
    }
    void Page(string name)
    {
        foreach(string page in pages)Get<StackPanel>(page).Visibility=page==name?Visibility.Visible:Visibility.Collapsed;
        var tab=Get<RadioButton>(name+"Tab");
        tab.IsChecked=true;
        Label("TitleText",tab.Content.ToString());
        Get<Button>("Save").Visibility=name=="About"?Visibility.Collapsed:Visibility.Visible;
        Label("Feedback","");
        Get<ScrollViewer>("Scroll").ScrollToTop();
    }
    void RemoteFields()=>Get<StackPanel>("RemoteFields").Visibility=Switch("Remote").IsChecked==true?Visibility.Visible:Visibility.Collapsed;
    void KeyState()
    {
        bool saved=read().profiles.TryGetValue("API",out var p) && !string.IsNullOrEmpty(p.secret) &&
            p.url==Input("Url").Text.Trim().TrimEnd('/');
        Get<Button>("Forget").Visibility=saved?Visibility.Visible:Visibility.Collapsed;
        Label("KeyStatus",saved?"Ключ сохранён":"");
    }
    void ForgetKey()
    {
        if(MessageBox.Show(window,"Удалить сохранённый ключ API?","VoiceKey",MessageBoxButton.YesNo,
            MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try
        {
            var next=Snapshot();
            next.profiles["API"].secret="";
            apply(next);
            Get<PasswordBox>("Password").Clear();
            KeyState();
            Label("Feedback","Ключ удалён");
        }
        catch(Exception ex){Label("Feedback",ex.Message);}
    }
    void Import()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Словари UTF-8 (*.txt;*.tsv)|*.txt;*.tsv"};
        if(dialog.ShowDialog(window)!=true)return;
        try
        {
            var input=Input("Dictionary");
            if(new FileInfo(dialog.FileName).Length>240000)throw new IOException("Слишком большой файл.");
            var data=(input.Text.TrimEnd()+"\r\n"+File.ReadAllText(dialog.FileName,new System.Text.UTF8Encoding(false,true))).Trim();
            if(data.Length>input.MaxLength)throw new IOException("Словарь ограничен 60 000 знаков.");
            new Lexicon(data,Array.Empty<int>());
            input.Text=data;
            Label("Feedback","Слова добавлены. Нажмите «Применить».");
        }
        catch(Exception e){Label("Feedback",e.Message);}
    }
    void State()
    {
        if(hardware!=Packages.HardwareInfo || device!=Engine.Device)Models();
        var p=read().Active();
        bool ready=Packages.Ready(p);
        Label("State",ready?status():"Нужна модель");
        string title=p.url!=Profile.Local?p.model+" · API":!ready?"Скачайте модель":Engine.Status=="Ожидание"?
            Packages.Model(p).Title+" · "+(Packages.UseGpu(p)?"GPU":"CPU"):Engine.Status;
        Label("Engine",title);
        Label("DeviceStatus",title);
    }
    void Refresh()
    {
        var cfg=read();
        Label("Shortcut",(cfg.hold?"Удерживайте ":"Нажмите ")+Hotkey.Describe(cfg.key));
        Label("Gesture",cfg.hold?"Отпустите для остановки":"Повторное нажатие остановит запись");
        Models();
        Topics();
    }
    void Save()
    {
        try
        {
            var cfg=read();
            var next=new Settings {
                key=this.key,device=int.Parse((string)Combo("Mic").SelectedValue),
                output=outputs[Combo("Output").SelectedIndex],sounds=Switch("Sound").IsChecked==true,
                hold=Combo("GestureMode").SelectedIndex==0
            };
            var local=next.Active();
            local.acceleration=backends[Combo("Backend").SelectedIndex];
            local.protocol=Combo("Mode").SelectedIndex==0?"ws":"http";
            local.model=cfg.profiles["Локально"].model;
            local.dictionary=Input("Dictionary").Text;
            local.topics=cfg.profiles["Локально"].topics;
            new Lexicon(local.dictionary,local.topics);
            bool exists=cfg.profiles.TryGetValue("API",out var old);
            if(Switch("Remote").IsChecked==true)
            {
                var p=new Profile {url=Input("Url").Text.Trim(),model=Input("RemoteModel").Text.Trim(),protocol=local.protocol};
                if(p.url==Profile.Local || p.model=="")throw new ArgumentException("Укажите адрес API и модель.");
                p.Validate();
                string key=Get<PasswordBox>("Password").Password.Trim();
                if(key!="")p.SetKey(key);
                else if(exists && old.url==p.url)p.secret=old.secret;
                next.profiles["API"]=p;
                next.current="API";
            }
            else
            {
                if(exists)next.profiles["API"]=old;
                if(Packages.Model(local)!=Packages.Giga && local.acceleration=="cuda" && (!Packages.Nvidia || !Packages.Cuda.Installed))
                {Page("Models");throw new ArgumentException(Packages.Nvidia?"Скачайте ускорение NVIDIA.":"Видеокарта NVIDIA не обнаружена.");}
            }
            apply(next);
            Get<PasswordBox>("Password").Clear();KeyState();
            Refresh();State();Page("Home");Label("Feedback","Настройки сохранены");
        }
        catch(Exception e){Label("Feedback",e.Message);}
    }
    static BitmapSource Logo()
    {
        using var stream=typeof(NativePanel).Assembly.GetManifestResourceStream("Brand.png");
        return BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
    }
    public void ShowTray(Forms.ContextMenuStrip actions)
    {
        if(flyout!=null){bool shown=flyout.IsVisible;flyout.Close();if(shown)return;}
        var point=Forms.Cursor.Position;
        var screen=Forms.Screen.FromPoint(point).WorkingArea;
        using var stream=typeof(NativePanel).Assembly.GetManifestResourceStream("tray");
        var popup=flyout=(Window)XamlReader.Load(stream);
        ElementHost.EnableModelessKeyboardInterop(popup);
        ((Image)popup.FindName("Mark")).Source=Logo();
        ((TextBlock)popup.FindName("Status")).Text=Packages.Ready(read().Active())?status():"Нужно скачать модель";
        var rows=(StackPanel)popup.FindName("Rows");
        void Row(Forms.ToolStripItem item,string glyph,string label)
        {
            var title=new TextBlock {Text=label,VerticalAlignment=VerticalAlignment.Center};
            var content=new DockPanel();
            content.Children.Add(new TextBlock{Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),Width=30,VerticalAlignment=VerticalAlignment.Center});
            content.Children.Add(title);
            var button=new Button{Content=content,IsEnabled=item.Enabled};
            button.Click+=(s,e)=>{popup.Close();item.PerformClick();};
            rows.Children.Add(button);
        }
        foreach(Forms.ToolStripItem item in actions.Items)
        {
            if(item is Forms.ToolStripSeparator){rows.Children.Add(new Separator {Margin=new Thickness(10,6,10,6)});continue;}
            if(!item.Available)continue;
            if(item is Forms.ToolStripMenuItem menu && menu.CheckOnClick)
                Row(item,menu.Checked?"\uE768":"\uE769",menu.Checked?"Продолжить":"Приостановить");
            else if(item is Forms.ToolStripMenuItem group && group.HasDropDownItems)
            {
                foreach(Forms.ToolStripItem child in group.DropDownItems)Row(child,"\uE8C8",child.Text);
            }
            else if(item.Text!="Ожидают вставки")
                Row(item,item.Text=="Выход"?"\uE7E8":item.Text.StartsWith("Настройки")?"\uE713":"\uE8C8",item.Text);
        }
        popup.SourceInitialized+=(s,e)=>{
            var transform=PresentationSource.FromVisual(popup).CompositionTarget.TransformFromDevice;
            var anchor=transform.Transform(new Point(point.X,point.Y));
            var tl=transform.Transform(new Point(screen.Left,screen.Top));
            var br=transform.Transform(new Point(screen.Right,screen.Bottom));
            popup.MaxHeight=br.Y-tl.Y;
            popup.Measure(new Size(popup.Width,popup.MaxHeight));
            popup.Left=Math.Max(tl.X,Math.Min(anchor.X-popup.Width/2,br.X-popup.Width));
            popup.Top=Math.Max(tl.Y,Math.Min(anchor.Y-popup.DesiredSize.Height,br.Y-popup.DesiredSize.Height));
        };
        popup.Deactivated+=(s,e)=>{if(popup.IsVisible)popup.Hide();};
        popup.Closed+=(s,e)=>{if(flyout==popup)flyout=null;};
        popup.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape)popup.Close();};
        popup.Show();popup.Activate();
    }
    public void Dispose()
    {
        closing=true;lifetime.Cancel();timer?.Stop();window?.Close();flyout?.Close();
    }
    public static void Check()
    {
        var cfg=new Settings();
        using var panel=new NativePanel(null,()=>cfg,_=>{},()=>"Проверка");
        panel.Create();
        using var ico=new System.Drawing.Icon(typeof(NativePanel).Assembly.GetManifestResourceStream("VoiceKey.ico"),16,16);
        using var tray=typeof(NativePanel).Assembly.GetManifestResourceStream("tray");
        var popup=(Window)XamlReader.Load(tray);
        popup.Close();
        foreach(string name in panel.pages)
        {
            panel.Page(name);
            var root=(FrameworkElement)panel.window.Content;
            root.Measure(new Size(850,710));root.Arrange(new Rect(0,0,850,710));root.UpdateLayout();
            if(name=="Words" || name=="Home" || name=="Models" || name=="Controls" || name=="About")
            {
                var image=new RenderTargetBitmap(850,710,96,96,PixelFormats.Pbgra32);
                image.Render(root);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
                using var output=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"));
                encoder.Save(output);
            }
        }
        if(panel.key!=163 || panel.Combo("Mic").SelectedValue==null || panel.Get<ItemsControl>("ModelList").Items.Count!=Packages.Models.Select(m=>m.Title).Distinct().Count() ||
           panel.Get<ItemsControl>("TopicList").Items.Count!=Lexicon.Names.Count)throw new Exception("Invalid UI bindings");
        panel.Page("Words");
        var tile=(Tile)panel.Get<ItemsControl>("ModelList").Items[0];
        using var cts=new CancellationTokenSource();
        tile.Transfer=cts;panel.transfers.Add(Id(tile),tile);
        panel.Refresh();
        panel.Input("Search").Text="стоматология";
        if(!panel.Input("Search").IsEnabled || !panel.Get<Button>("Save").IsEnabled ||
           panel.Get<ItemsControl>("TopicList").Items.Count!=1 || !panel.Combo("Backend").IsEnabled)
            throw new Exception("Download blocked settings or search");
        if(panel.Get<Button>("Forget").Visibility!=Visibility.Collapsed)throw new Exception("Missing API key should not offer deletion");
        Console.WriteLine("OK: six pages, model and dictionary catalogs");
    }
}
