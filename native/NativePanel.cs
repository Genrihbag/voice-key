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
    readonly string[] pages={"Home","FilesPage","HistoryPage","Models","Words","Controls","About"};
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string StartupName="VoiceKeyNative";
    static string StartupCommand=>"\""+Forms.Application.ExecutablePath+"\" --startup";
    bool startup;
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
    bool listening;
    bool WantsCuda=>Combo("Backend").SelectedIndex!=2 && Packages.Nvidia;
    public NativePanel(Hotkey hotkey,Func<Settings> read,Action<Settings> apply,Func<string> status)
    {
        this.hotkey=hotkey;this.read=read;this.apply=apply;this.status=status;
        if(hotkey==null)return;
        retention.Tick+=(s,e)=>CheckRetention();
        retention.Start();
        CheckRetention();
        CheckWeights();
    }
    void EndCapture()
    {
        if(!listening)return;
        hotkey.Listen(null);
        listening=false;
        Get<Button>("Key").Content=Hotkey.Describe(read().key);
    }

    void SetShortcut(int value)
    {
        EndCapture();
        try
        {
            var next=Snapshot();
            next.key=value;
            apply(next);
            Label("Feedback","Клавиша диктовки сохранена");
        }
        catch(Exception ex){Label("Feedback",ex.Message);}
        Get<Button>("Key").Content=Hotkey.Describe(read().key);
        RefreshDashboard();
    }

    public void Open(bool settings=false)
    {
        if(window==null)Create();
        if(settings)Page("Controls");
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
        var shortcut=Get<Button>("Key");
        shortcut.Content=Hotkey.Describe(cfg.key);
        shortcut.Click+=(s,e)=>{
            if(listening){EndCapture();return;}
            listening=hotkey.Listen(SetShortcut);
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
        Combo("Mode").SelectedIndex=cfg.Active().protocol=="ws"?0:1;
        Combo("Backend").SelectedIndex=Math.Max(0,Array.IndexOf(backends,local.acceleration));
        foreach(var name in new[]{"Backend","Limits","IdleTime","LiveInterval","LiveConfirmations","Mic","Mode","GestureMode","Output","HistoryDays","Provider","CloudModel"})
        {
            Combo(name).PreviewMouseWheel+=(s,e)=>{
                var box=(ComboBox)s;
                if(box.IsDropDownOpen || !box.IsKeyboardFocusWithin)return;
                var scroll=Get<ScrollViewer>("Scroll");
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset-e.Delta);
                e.Handled=true;
            };
        }
        Combo("Limits").SelectedIndex=local.budget>=0 && local.budget<=2?local.budget:1;
        Combo("IdleTime").SelectedValue=local.idleSeconds.ToString();
        if(Combo("IdleTime").SelectedIndex<0)Combo("IdleTime").SelectedIndex=0;
        Combo("LiveInterval").SelectedValue=local.LiveInterval.ToString();
        Combo("LiveConfirmations").SelectedValue=local.Confirmations.ToString();
        Combo("GestureMode").SelectedIndex=cfg.hold?0:1;
        Switch("Sound").IsChecked=cfg.sounds;
        Switch("CursorStatus").IsChecked=cfg.cursorStatus;
        Switch("Proofreading").IsChecked=cfg.proofreading;
        Switch("LiveProofreading").IsChecked=cfg.liveProofreading;
        Combo("Mode").SelectionChanged+=(s,e)=>ModeHint();
        Get<RadioButton>("QuickLive").Click+=(s,e)=>QuickMode(true);
        Get<RadioButton>("QuickFinal").Click+=(s,e)=>QuickMode(false);
        InitDashboard();
        InitFiles();
        InitHistory();
        Get<Grid>("PageArea").SizeChanged+=(s,e)=>LayoutPages(e.NewSize.Width);
        try
        {
            using var run=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            startup=string.Equals(run?.GetValue(StartupName) as string,StartupCommand,StringComparison.OrdinalIgnoreCase);
            Switch("Startup").IsChecked=startup;
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)
        {
            Switch("Startup").IsEnabled=false;
            Switch("Startup").ToolTip="Нет доступа к автозапуску Windows.";
        }
        Input("Dictionary").Text=local.dictionary;
        InitCatalog();
        InitUpdates();
        Get<Button>("Import").Click+=(s,e)=>Import();
        Switch("Remote").IsChecked=cfg.current!="Локально";
        Combo("Provider").SelectedIndex=cfg.current=="OpenRouter"?0:cfg.current=="Hugging Face"?1:
            cfg.profiles.ContainsKey("API")?2:0;
        Combo("Provider").SelectionChanged+=(s,e)=>SelectProvider();
        Get<Button>("RefreshCloud").Click+=(s,e)=>RefreshCloud();
        SelectProvider();
        Get<Button>("Forget").Click+=(s,e)=>ForgetKey();
        Input("Url").TextChanged+=(s,e)=>KeyState();
        Switch("Remote").Click+=(s,e)=>{RemoteFields();if(Cloud && Combo("CloudModel").Items.Count==0)RefreshCloud();};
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
    void LayoutPages(double width)
    {
        bool wide=width>=900;
        foreach(var grid in new[]{Get<Grid>("SettingsGrid"),Dash<Grid>("OverviewGrid"),FileControl<Grid>("MediaGrid")})
        {
            grid.ColumnDefinitions[1].Width=wide?new GridLength(1,GridUnitType.Star):new GridLength(0);
            var second=(FrameworkElement)grid.Children[1];
            Grid.SetRow(second,wide?0:1);
            Grid.SetColumn(second,wide?1:0);
            second.Margin=new Thickness(wide?12:0,0,0,0);
        }
        FileControl<TextBox>("Transcript").MaxHeight=wide?640:240;
        Get<Border>("QuickModes").HorizontalAlignment=wide?HorizontalAlignment.Left:HorizontalAlignment.Stretch;
        Get<Border>("QuickModes").Width=wide?360:double.NaN;
        foreach(string name in new[]{"ModelList","RouterList","TopicList","ReleaseList"})
            Get<ItemsControl>(name).Tag=Math.Floor((width+10)/(wide?2:1));
    }

    void Page(string name)
    {
        Get<DockPanel>("Workspace").MaxWidth=name=="HistoryPage"?880:1320;
        foreach(string page in pages)Get<StackPanel>(page).Visibility=page==name?Visibility.Visible:Visibility.Collapsed;
        var tab=Get<RadioButton>(name+"Tab");
        if(tab.IsChecked!=true){tab.IsChecked=true;return;}
        Label("TitleText",tab.Content.ToString());
        Get<Button>("Save").Visibility=name=="Words" || name=="Controls"?Visibility.Visible:Visibility.Collapsed;
        if(name=="Home")RefreshDashboard();
        if(name=="FilesPage")ShowFiles();
        if(name=="HistoryPage")ShowHistory();
        Label("Feedback","");
        Get<ScrollViewer>("Scroll").ScrollToTop();
    }
    string ProviderId=>Combo("Provider").SelectedIndex==0?"OpenRouter":Combo("Provider").SelectedIndex==1?"Hugging Face":"API";
    bool Cloud=>Switch("Remote").IsChecked==true && ProviderId!="API";
    string ProviderUrl=>ProviderId=="OpenRouter"?Providers.OpenRouter:ProviderId=="Hugging Face"?Providers.HuggingFace:Input("Url").Text.Trim().TrimEnd('/');
    int catalogRequest;
    void ModeHint()
    {
        bool live=Combo("Mode").SelectedIndex==0;
        Get<StackPanel>("LiveTiming").Visibility=live?Visibility.Visible:Visibility.Collapsed;
        Combo("LiveConfirmations").IsEnabled=!Cloud;
        Label("StabilityHint",Cloud?"Провайдер возвращает готовые фразы без промежуточных версий.":
            "Сколько раз подряд должен совпасть текст перед вставкой. Больше проверок — дольше ожидание.");
        Switch("LiveProofreading").Visibility=live?Visibility.Visible:Visibility.Collapsed;
        Switch("Proofreading").Visibility=live?Visibility.Collapsed:Visibility.Visible;
        Label("ModeHint",live && Cloud?"Аудио отправляется по фразам. Интервал задаёт паузу для отправки. Возможна оплата каждого запроса.":
            live?"Текст появляется по ходу речи. Исправления применяются до вставки каждого фрагмента.":
            "Весь текст вставляется за один раз. Для проверки доступна вся фраза.");
    }
    void QuickMode(bool live)
    {
        try
        {
            var next=Snapshot();
            next.Active().protocol=next.profiles["Локально"].protocol=live?"ws":"http";
            apply(next);
            Combo("Mode").SelectedIndex=live?0:1;
            Label("Feedback","");
        }
        catch(Exception ex){Label("Feedback",ex.Message);}
        finally {State();}
    }
    void RemoteFields()
    {
        Get<StackPanel>("RemoteFields").Visibility=Switch("Remote").IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        Get<Button>("ConnectOnly").Visibility=Cloud && ProviderId=="OpenRouter"?Visibility.Visible:Visibility.Collapsed;
        Get<StackPanel>("CustomUrl").Visibility=Get<StackPanel>("ManualModel").Visibility=ProviderId=="API"?Visibility.Visible:Visibility.Collapsed;
        Get<DockPanel>("CloudModels").Visibility=Get<TextBlock>("CloudNote").Visibility=Cloud?Visibility.Visible:Visibility.Collapsed;
        ModeHint();
    }
    void SelectProvider()
    {
        catalogRequest++;
        Get<Button>("RefreshCloud").IsEnabled=true;
        Get<PasswordBox>("Password").Clear();
        var cfg=read();
        cfg.profiles.TryGetValue(ProviderId,out var p);
        Input("Url").Text=ProviderId=="API"?p?.url??"":"";
        Input("RemoteModel").Text=p?.model??"";
        Combo("CloudModel").ItemsSource=ProviderId=="OpenRouter" && cfg.RouterConnected?RouterIds(cfg):p==null?Array.Empty<string>():new[]{p.model};
        Combo("CloudModel").SelectedItem=p?.model;
        RemoteFields();KeyState();
        Label("CloudNote","В Live каждая фраза отправляется отдельным запросом.");
        if(Cloud && window.IsVisible && hotkey!=null && p==null)RefreshCloud();
    }
    async void RefreshCloud()
    {
        if(!Cloud)return;
        int request=++catalogRequest;
        var button=Get<Button>("RefreshCloud");
        button.IsEnabled=false;
        Label("CloudNote","Получаю модели…");
        try
        {
            var models=await Providers.Models(ProviderUrl,lifetime.Token);
            if(request!=catalogRequest || closing)return;
            if(models.Length==0)throw new IOException("Нет доступных моделей.");
            var list=Combo("CloudModel");
            string selected=list.SelectedItem as string;
            list.ItemsSource=models;
            list.SelectedItem=models.Contains(selected)?selected:models.FirstOrDefault(x=>x.EndsWith("/whisper-large-v3-turbo"))??models[0];
            Label("CloudNote","В Live каждая фраза отправляется отдельным запросом.");
        }
        catch(Exception e)
        {
            if(request==catalogRequest && !closing)Label("CloudNote",e is IOException?e.Message:"Не удалось загрузить список. Повторите позже.");
        }
        finally {if(request==catalogRequest)button.IsEnabled=true;}
    }
    void KeyState()
    {
        bool saved=read().profiles.TryGetValue(ProviderId,out var p) && !string.IsNullOrEmpty(p.secret) &&
            p.url==ProviderUrl;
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
            next.profiles[ProviderId].secret="";
            if(Cloud && next.current==ProviderId)next.current="Локально";
            apply(next);
            if(next.current=="Локально" && Cloud){Switch("Remote").IsChecked=false;RemoteFields();}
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
            Label("Feedback","Слова добавлены. Нажмите «Сохранить».");
        }
        catch(Exception e){Label("Feedback",e.Message);}
    }
    void State()
    {
        if(hardware!=Packages.HardwareInfo || device!=Engine.Device)Models();
        var p=read().Active();
        bool ready=Packages.Ready(p);
        var active=FileBusy && files!=null?Packages.Models.FirstOrDefault(m=>m.Id==SelectedFileModel):null;
        string backend=string.IsNullOrEmpty(device)?(Packages.UseGpu(p)?"GPU":"CPU"):device.StartsWith("GPU")?"GPU":"CPU";
        Label("Engine",active!=null?active.Title+"\n"+backend:p.url!=Profile.Local?read().current+" · "+p.model:
            ready?Packages.Model(p).Title+"\n"+backend:"");
        Get<RadioButton>(p.protocol=="ws"?"QuickLive":"QuickFinal").IsChecked=true;
        if(Get<StackPanel>("Home").Visibility==Visibility.Visible)RefreshDashboard();
    }
    void Refresh()
    {
        Models();
        Topics();
    }
    void Save()
    {
        try
        {
            var cfg=read();
            if(Get<StackPanel>("Words").Visibility==Visibility.Visible)
            {
                var updated=Snapshot();
                var terms=updated.profiles["Локально"];
                terms.dictionary=Input("Dictionary").Text;
                new Lexicon(terms.dictionary,terms.topics);
                apply(updated);
                Label("Feedback","Словарь сохранён");
                return;
            }
            var next=new Settings {
                key=cfg.key,device=int.Parse((string)Combo("Mic").SelectedValue),
                output=outputs[Combo("Output").SelectedIndex],sounds=Switch("Sound").IsChecked==true,
                hold=Combo("GestureMode").SelectedIndex==0,
                keepHistory=Switch("KeepHistory").IsChecked==true,fileModel=cfg.fileModel,
                historyDays=int.Parse((string)Combo("HistoryDays").SelectedValue),
                routerModels=cfg.routerModels,
                liveProofreading=Switch("LiveProofreading").IsChecked==true,
                proofreading=Switch("Proofreading").IsChecked==true,cursorStatus=Switch("CursorStatus").IsChecked==true
            };
            var local=next.Active();
            local.acceleration=backends[Combo("Backend").SelectedIndex];
            bool pendingGpu=local.acceleration=="cuda" && (!Packages.Nvidia || !Packages.Cuda.Installed);
            if(pendingGpu)local.acceleration=cfg.profiles["Локально"].acceleration=="cpu"?"cpu":"auto";
            local.budget=Combo("Limits").SelectedIndex;
            local.idleSeconds=int.Parse((string)Combo("IdleTime").SelectedValue);
            local.liveIntervalMs=int.Parse((string)Combo("LiveInterval").SelectedValue);
            local.liveConfirmations=int.Parse((string)Combo("LiveConfirmations").SelectedValue);
            local.protocol=Combo("Mode").SelectedIndex==0?"ws":"http";
            local.model=cfg.profiles["Локально"].model;
            local.dictionary=Input("Dictionary").Text;
            local.topics=cfg.profiles["Локально"].topics;
            new Lexicon(local.dictionary,local.topics);
            foreach(var pair in cfg.profiles)
                if(pair.Key!="Локально")next.profiles[pair.Key]=pair.Value;
            bool exists=cfg.profiles.TryGetValue(ProviderId,out var old);
            if(Switch("Remote").IsChecked==true)
            {
                var p=new Profile {url=ProviderUrl,model=Cloud?(Combo("CloudModel").SelectedItem as string??""):Input("RemoteModel").Text.Trim(),
                    protocol=local.protocol,liveIntervalMs=local.LiveInterval,liveConfirmations=local.Confirmations};
                if(p.url==Profile.Local || p.model=="")throw new ArgumentException("Укажите адрес API и модель.");
                p.Validate();
                string key=Get<PasswordBox>("Password").Password.Trim();
                if(key!="")p.SetKey(key);
                else if(exists && old.url==p.url)p.secret=old.secret;
                if(Cloud && p.secret=="")throw new ArgumentException("Введите API-ключ провайдера.");
                next.profiles[ProviderId]=p;
                if(ProviderId=="OpenRouter")next.routerModels=Combo("CloudModel").Items.Cast<string>().ToArray();
                next.current=ProviderId;
            }
            if(hotkey!=null && next.historyDays>0 && (cfg.historyDays==0 || next.historyDays<cfg.historyDays) &&
                MessageBox.Show(window,$"Удалить из истории записи и копии файлов старше {next.historyDays} дней?",
                    "Автоудаление",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            apply(next);
            if(next.historyDays!=cfg.historyDays)CheckRetention();
            Get<PasswordBox>("Password").Clear();KeyState();
            bool enabled=Switch("Startup").IsChecked==true;
            if(enabled!=startup)
            {
                try
                {
                    if(enabled && StartupCommand.Length>260)throw new IOException("Слишком длинный путь к VoiceKey.");
                    using var run=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                    if(enabled)run.SetValue(StartupName,StartupCommand);
                    else run.DeleteValue(StartupName,false);
                    startup=enabled;
                }
                catch(Exception ex)
                {
                    Switch("Startup").IsChecked=startup;
                    throw new IOException("Не удалось изменить автозапуск: "+ex.Message,ex);
                }
            }
            Refresh();State();
            Label("Feedback",!pendingGpu?"Настройки сохранены":!Packages.Nvidia?
                "Настройки сохранены. Для GPU нужен драйвер NVIDIA.":
                transfers.ContainsKey(Packages.Cuda.Title)?"Настройки сохранены. GPU включится после загрузки CUDA.":
                "Настройки сохранены. Чтобы включить GPU, скачайте CUDA.");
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
            var button=new Button{Content=content,IsEnabled=item.Enabled,
                BorderBrush=label=="Выход"?Brushes.Firebrick:label=="Приостановить"?Brushes.DarkGoldenrod:
                    label=="Продолжить"?Brushes.SeaGreen:Brushes.RoyalBlue};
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
        closing=true;retention.Stop();lifetime.Cancel();timer?.Stop();
        historyWork?.Wait();
        window?.Close();flyout?.Close();
    }
    public static void Check()
    {
        var cfg=new Settings();
        using var panel=new NativePanel(null,()=>cfg,next=>cfg=next,()=>"Проверка");
        panel.Create();
        panel.ReadSystemLoad();
        panel.ReadSystemLoad();
        if(panel.Dash<ProgressBar>("RamBar").Value<=0)throw new Exception("Memory meter");
        panel.QuickMode(false);
        if(cfg.Active().protocol!="http" || panel.Combo("Mode").SelectedIndex!=1 ||
           panel.Get<StackPanel>("LiveTiming").Visibility!=Visibility.Collapsed)throw new Exception("Quick Final");
        panel.QuickMode(true);
        if(cfg.Active().protocol!="ws" || panel.Combo("Mode").SelectedIndex!=0 ||
           panel.Get<StackPanel>("LiveTiming").Visibility!=Visibility.Visible)throw new Exception("Quick Live");
        panel.Remember("Проверка истории. Вторая фраза.",DateTime.Now,"Диктовка",cfg.Active());
        using var ico=new System.Drawing.Icon(typeof(NativePanel).Assembly.GetManifestResourceStream("VoiceKey.ico"),16,16);
        using var tray=typeof(NativePanel).Assembly.GetManifestResourceStream("tray");
        var popup=(Window)XamlReader.Load(tray);
        popup.Close();
        foreach(string name in panel.pages)
        {
            panel.Page(name);
            if(name=="Controls")panel.Combo("Backend").SelectedIndex=1;
            if(name=="FilesPage")
            {
                panel.FileControl<Border>("Result").Visibility=Visibility.Visible;
                panel.FileControl<TextBox>("Transcript").Text="Пример готовой расшифровки.";
            }
            if(name=="About")
            {
                var update=panel.Get<Button>("FetchUpdate");
                panel.HasPending=()=>true;
                panel.CanUpdate=()=>true;
                if(panel.ReadyToInstall() || !update.IsEnabled || update.Content.ToString()!="Всё равно обновить" ||
                   update.Background.ToString()!="#FFB4232D")throw new Exception("Missing pending text warning");
                update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,update));
                if(!panel.ReadyToInstall())throw new Exception("Pending override failed");
                panel.CanUpdate=()=>false;
                if(panel.ReadyToInstall() || update.IsEnabled || update.Content.ToString()!="Обновить и перезапустить")
                    throw new Exception("Update allowed during active work");
                panel.CanUpdate=()=>true;
                if(panel.ReadyToInstall())throw new Exception("Stale pending override");
                panel.HasPending=()=>false;
                if(!panel.ReadyToInstall())throw new Exception("Update blocked after copying");
                update.Tag=null;
                var releases=new[]{
                    new Release{tag_name="v"+currentVersion,body="### История\n- **Версии расшифровок**\\n- Модель и время\nSHA-256: test"},
                    new Release{tag_name="v0.1.5",body="Расшифровка файлов и автоудаление истории."}
                };
                if(releases[0].Notes!="История\n• Версии расшифровок\n• Модель и время")throw new Exception("Release formatting");
                panel.Get<ItemsControl>("ReleaseList").ItemsSource=releases;
            }
            var root=(FrameworkElement)panel.window.Content;
            root.Measure(new Size(850,710));root.Arrange(new Rect(0,0,850,710));root.UpdateLayout();
            if(name=="Models")
            {
                var list=panel.Get<ItemsControl>("ModelList");
                var row=(ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
                ((Expander)list.ItemTemplate.FindName("Package",row)).IsExpanded=true;
                root.UpdateLayout();
            }
            if(name=="HistoryPage")
            {
                var list=panel.historyList;
                var row=(ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
                var expand=(System.Windows.Controls.Primitives.ToggleButton)list.ItemTemplate.FindName("Expand",row);
                FitHistoryRow(expand);
                if(expand.IsEnabled)throw new Exception("Short history entry expanded");
                var delete=(Button)list.ItemTemplate.FindName("Delete",row);
                delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,delete));
                if(list.Items.Count!=0)throw new Exception("History delete");
                panel.Remember(string.Concat(Enumerable.Repeat("Длинная запись. ",15)),DateTime.Now,"Диктовка",cfg.Active());
                root.UpdateLayout();
                row=(ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
                expand=(System.Windows.Controls.Primitives.ToggleButton)list.ItemTemplate.FindName("Expand",row);
                FitHistoryRow(expand);
                if(!expand.IsEnabled)throw new Exception("Clipped history entry cannot expand");
                cfg.historyDays=30;
                panel.Remember("Старая запись",DateTime.Now.AddDays(-31),"Диктовка",cfg.Active());
                panel.CheckRetention();
                if(list.Items.Count!=1 || !((Transcript[])list.Items[0])[0].Text.StartsWith("Длинная"))throw new Exception("History retention");
                cfg.historyDays=0;
                var now=DateTime.Now;
                panel.QueueHistory(new Transcript("Первая расшифровка.",now.AddMinutes(-1),"Встреча.ogg","GigaAM v4 CTC · INT8"){Fingerprint="sample"});
                panel.QueueHistory(new Transcript("Вторая расшифровка.",now,"Встреча.ogg","Whisper Large v3 · FP16"){Fingerprint="sample",Revision=2});
                root.UpdateLayout();
                row=(ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
                var versions=(ComboBox)list.ItemTemplate.FindName("Versions",row);
                var copy=(Button)list.ItemTemplate.FindName("Copy",row);
                if(list.Items.Count!=2 || versions.Items.Count!=2 || ((Transcript)copy.DataContext).Revision!=2)
                    throw new Exception("Latest file revision");
                versions.SelectedIndex=1;
                root.UpdateLayout();
                if(((Transcript)copy.DataContext).Text!="Первая расшифровка.")throw new Exception("Version selection");
                versions.SelectedIndex=0;
                root.UpdateLayout();
                FitHistoryRow((System.Windows.Controls.Primitives.ToggleButton)list.ItemTemplate.FindName("Expand",row));
            }
            foreach(int width in new[]{850,1440})
            {
                root.Measure(new Size(width,710));root.Arrange(new Rect(0,0,width,710));root.UpdateLayout();
                if(name=="Home" && Grid.GetColumn(panel.Dash<Grid>("OverviewGrid").Children[1])!=(width==850?0:1))
                    throw new Exception("Dashboard columns");
                var image=new RenderTargetBitmap(width,710,96,96,PixelFormats.Pbgra32);
                image.Render(root);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
                using var output=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+(width==850?"":"-wide")+".png"));
                encoder.Save(output);
            }
        }
        if(cfg.key!=163 || panel.Combo("Mic").SelectedValue==null || panel.Get<ItemsControl>("ModelList").Items.Count!=Packages.Models.Select(m=>m.Title).Distinct().Count() ||
           panel.Get<ItemsControl>("TopicList").Items.Count!=Lexicon.Names.Count)throw new Exception("Invalid UI bindings");
        panel.Page("FilesPage");
        panel.ChooseMedia(typeof(NativePanel).Assembly.Location);
        var detach=panel.FileControl<Button>("Detach");
        if(detach.Visibility!=Visibility.Visible)throw new Exception("No file removal action");
        panel.FileControl<TextBox>("Transcript").Text="Пример";
        panel.FileControl<Border>("Result").Visibility=Visibility.Visible;
        detach.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,detach));
        panel.Page("Home");
        panel.Page("FilesPage");
        if(panel.mediaPath!=null || panel.FileControl<Button>("Start").IsEnabled ||
           detach.Visibility!=Visibility.Collapsed || panel.FileControl<TextBlock>("Filename").ToolTip!=null ||
           panel.FileControl<Border>("Result").Visibility!=Visibility.Collapsed ||
           panel.FileControl<TextBox>("Transcript").Text!="")throw new Exception("File did not detach cleanly");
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
        panel.Page("Controls");
        panel.SetShortcut(256 | (int)Forms.Keys.Space);
        panel.Combo("Backend").SelectedIndex=1;
        panel.Switch("Sound").IsChecked=false;
        panel.Save();
        bool cudaReady=Packages.Nvidia && Packages.Cuda.Installed;
        if(cfg.sounds || cfg.key!=288 || !Hotkey.Matches(cfg.key,32,256) ||
           cfg.Active().acceleration!=(cudaReady?"cuda":"auto") ||
           panel.Get<DockPanel>("CudaRow").Visibility!=Visibility.Visible ||
           (!cudaReady && !panel.Get<TextBlock>("Feedback").Text.StartsWith("Настройки сохранены")) ||
           (Packages.Nvidia && !cudaReady && panel.Get<Button>("CudaButton").Visibility!=Visibility.Visible))
            throw new Exception("GPU selection blocked unrelated settings");
        Console.WriteLine(cudaReady?"OK: installed CUDA selection":"OK: Ctrl+Space and settings saved without CUDA");
        panel.Combo("Backend").SelectedIndex=Packages.Nvidia && Packages.Cuda.Installed?1:0;
        panel.Combo("IdleTime").SelectedValue="0";
        panel.Combo("LiveInterval").SelectedValue="400";
        panel.Combo("LiveConfirmations").SelectedValue="4";
        panel.Switch("CursorStatus").IsChecked=true;
        Hotkey.CheckShortcut(panel.SetShortcut,()=>cfg.key);
        if(cfg.key!=86 || cfg.cursorStatus || panel.Get<Button>("Key").Content.ToString()!="V" ||
           panel.Dash<TextBlock>("Keys").Text!="V" || !Hotkey.Matches(cfg.key,86,0) ||
           Hotkey.Matches(cfg.key,86,256) || Hotkey.Matches(cfg.key,163,0))
            throw new Exception("Shortcut did not take effect independently");
        panel.Save();
        if(panel.Get<StackPanel>("Controls").Visibility!=Visibility.Visible || !cfg.cursorStatus ||
            cfg.Active().acceleration!=(Packages.Nvidia && Packages.Cuda.Installed?"cuda":"auto"))
            throw new Exception("Settings changed device or page");
        var settingsPath=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Guid.NewGuid().ToString("N")+".json");
        try
        {
            new Settings().Save(settingsPath);
            cfg.Save(settingsPath);
            var reloaded=Settings.Load(settingsPath);
            if(reloaded.Active().acceleration!=cfg.Active().acceleration || !reloaded.cursorStatus || reloaded.key!=86 ||
               reloaded.Active().idleSeconds!=0 || reloaded.FileProfile().idleSeconds!=0 || reloaded.Active().liveIntervalMs!=400)
                throw new Exception("Device and overlay settings lost after restart");
            using var reopened=new NativePanel(null,()=>reloaded,_=>{},()=>"Проверка");
            reopened.Create();
            reopened.Page("Home");
            if(reopened.Dash<TextBlock>("Keys").Text!="V" || reopened.Get<Button>("Key").Content.ToString()!="V" ||
                reopened.Combo("IdleTime").SelectedValue as string!="0" || reopened.Combo("LiveInterval").SelectedValue as string!="400" ||
                reopened.Combo("LiveConfirmations").SelectedValue as string!="4")
                throw new Exception("Shortcut display after restart");
            Console.WriteLine("OK: V capture, hold, release, Ctrl+V passthrough and settings reload");
        }
        finally {File.Delete(settingsPath);}
        panel.Switch("Remote").IsChecked=true;
        panel.Combo("Limits").SelectedIndex=0;
        panel.Combo("CloudModel").ItemsSource=new[]{"test/voice","test/file"};
        panel.Combo("CloudModel").SelectedIndex=0;
        panel.Get<PasswordBox>("Password").Password="test-only";
        panel.ConnectRouter();
        if(cfg.current!="Локально" || panel.Get<ItemsControl>("RouterList").Items.Count!=2)
            throw new Exception("Connecting changed dictation");
        panel.Page("FilesPage");
        panel.FileModels.SelectedValue=Settings.RouterPrefix+"test/file";
        if(cfg.FileProfile().model!="test/file" || cfg.Active().url!=Profile.Local)
            throw new Exception("File selection changed dictation");
        var noKey=panel.Snapshot();
        noKey.profiles["OpenRouter"].secret="";
        try {noKey.FileProfile();throw new Exception("Missing key silently changed file provider");}
        catch(InvalidOperationException){}
        panel.Switch("Remote").IsChecked=true;
        panel.Combo("Mode").SelectedIndex=1;
        foreach(var url in new[]{Providers.OpenRouter,Providers.HuggingFace})
        {
            panel.Combo("Provider").SelectedIndex=url==Providers.OpenRouter?0:1;
            panel.Combo("CloudModel").ItemsSource=new[]{"test/model"};
            panel.Combo("CloudModel").SelectedIndex=0;
            panel.Get<PasswordBox>("Password").Password="test-only";
            panel.Save();
            if(panel.Snapshot().FileProfile().model!="test/file" || cfg.Active().url!=url || cfg.Active().protocol!="http" || cfg.Active().model!="test/model" ||
                cfg.Active().Key()!="test-only")throw new Exception("Provider profile failed");
            panel.QuickMode(true);
            if(cfg.Active().protocol!="ws" || cfg.Active().LiveInterval!=400 ||
               panel.Get<StackPanel>("LiveTiming").Visibility!=Visibility.Visible)throw new Exception("Cloud Live settings");
            panel.QuickMode(false);
        }
        panel.Switch("Remote").IsChecked=false;
        panel.Save();
        if(cfg.Active().url!=Profile.Local || cfg.Active().budget!=0 || cfg.profiles.Count!=3)
            throw new Exception("Local profile failed");
        panel.Combo("ModelFilter").SelectedIndex=0;
        panel.Input("ModelSearch").Text="gIgAaM";
        var models=panel.Get<ItemsControl>("ModelList");
        if(models.Items.Count!=1 || ((Tile)models.Items[0]).Model!=Packages.Giga)throw new Exception("Model search");
        panel.Input("ModelSearch").Clear();
        panel.transfers.Clear();
        panel.Combo("ModelSort").SelectedIndex=2;
        var sizes=models.Items.Cast<Tile>().Select(t=>t.Model.Size).ToArray();
        if(!sizes.SequenceEqual(sizes.OrderBy(size=>size)))throw new Exception("Size sorting");
        panel.Combo("ModelFilter").SelectedIndex=1;
        if(models.Items.Count!=Packages.Models.Where(m=>m.Available).Select(m=>m.Title).Distinct().Count() ||
           models.Items.Cast<Tile>().Any(t=>!t.Installed))throw new Exception("Installed models");
        if(Packages.Giga.Available)
        {
            panel.Page("FilesPage");
            panel.FileModels.SelectedValue=Packages.Giga.Id;
            var restored=panel.Snapshot();
            if(restored.FileProfile().model!=Packages.Giga.Id || restored.Active().model==Packages.Giga.Id)
                throw new Exception("Independent local models");
        }
        Console.WriteLine("OK: seven pages, history, file selection, independent models and settings");
    }
}
