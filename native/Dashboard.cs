using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

internal sealed partial class NativePanel
{
    StackPanel dashboard;
    bool switchingModel,readingVram;
    DateTime nextVram;
    long lastIdle,lastTotal;
    public Action CopyPending;
    string pendingLabel="";
    public void PendingStatus(string message)
    {
        pendingLabel=message;
        if(dashboard==null)return;
        Dash<Border>("Pending").Visibility=message==""?Visibility.Collapsed:Visibility.Visible;
        Dash<TextBlock>("PendingLabel").Text=message;
    }
    T Dash<T>(string name) where T:class => (T)dashboard.FindName(name);

    void InitDashboard()
    {
        using var stream=typeof(NativePanel).Assembly.GetManifestResourceStream("dashboard");
        dashboard=(StackPanel)XamlReader.Load(stream);
        Get<StackPanel>("DashboardHost").Children.Add(dashboard);
        InitBenchmark();
        Dash<Button>("CopyPending").Click+=(s,e)=>CopyPending?.Invoke();
        PendingStatus(pendingLabel);
        var picker=Dash<ComboBox>("QuickModel");
        picker.DropDownOpened+=(s,e)=>{
            picker.Items.Clear();
            foreach(var m in Packages.Models.Where(m=>m.Available))
                picker.Items.Add(new ComboBoxItem {Tag=m,Content=m.Title+"  ·  "+m});
            if(picker.Items.Count==0)
                picker.Items.Add(new ComboBoxItem {IsEnabled=false,Content="Нет установленных моделей"});
        };
        picker.SelectionChanged+=(s,e)=>{
            if(switchingModel || !(picker.SelectedItem is ComboBoxItem item) || !(item.Tag is Packages m))return;
            switchingModel=true;
            try
            {
                var next=Snapshot();
                if(next.current=="Локально" && next.Active().model==m.Id)return;
                next.current="Локально";
                next.profiles["Локально"].model=m.Id;
                if(!Packages.Ready(next.Active()))throw new InvalidOperationException("Проверьте модель и ускорение в настройках.");
                apply(next);
                Switch("Remote").IsChecked=false;
                RemoteFields();
                selections[m.Title]=m;
                Refresh();
                State();
                Label("Feedback","Модель включена: "+m.Title+" · "+m.Precision);
            }
            catch(Exception ex){Label("Feedback",ex.Message);}
            finally {picker.SelectedIndex=-1;switchingModel=false;}
        };
        picker.PreviewMouseWheel+=(s,e)=>{if(!picker.IsDropDownOpen && picker.IsKeyboardFocusWithin)e.Handled=true;};
        var test=Dash<Button>("TryVoice");
        test.Click+=(s,e)=>{
            var panel=Get<StackPanel>("TestPanel");
            bool show=panel.Visibility!=Visibility.Visible;
            panel.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            test.Content=show?"Скрыть проверку":"Проверить диктовку";
            if(show){Input("Test").Focus();panel.BringIntoView();}
        };
        dashboard.IsVisibleChanged+=(s,e)=>{lastTotal=0;if(dashboard.IsVisible)RefreshDashboard();};
        RefreshDashboard();
    }

    void RefreshDashboard()
    {
        if(dashboard==null || closing)return;
        var cfg=read();
        var p=cfg.Active();
        bool local=p.url==Profile.Local;
        Dash<ComboBox>("QuickModel").IsEnabled=!BenchmarkBusy;
        Dash<Button>("Benchmark").IsEnabled=BenchmarkBusy || (local && Packages.Ready(p));
        Dash<Button>("TryVoice").IsEnabled=!BenchmarkBusy;
        var model=local?Packages.Model(p):null;
        Dash<TextBlock>("ModelTitle").Text=local?model.Title+" · "+model.Precision:p.model;
        string state=Engine.Status,backend=Engine.Device;
        Dash<TextBlock>("ModelState").Text=!local?cfg.current:!Packages.Ready(p)?"Проверьте установку в разделе «Модели»":
            state.StartsWith("Загрузка ")?"Загрузка модели…":
            state==model.Title+" · "+backend?"Локально · "+backend:
            state=="Ожидание" || FileBusy?"Локально · "+(Packages.UseGpu(p)?"GPU":"CPU"):"Модель недоступна";
        Dash<TextBlock>("Keys").Text=Hotkey.Describe(cfg.key);
        Dash<TextBlock>("HowTo").Text=cfg.hold?"Удерживайте во время диктовки":"Нажмите для начала и остановки";
        bool gpu=Packages.Nvidia && cfg.profiles["Локально"].acceleration!="cpu" && Packages.TotalVramMiB>0;
        Dash<TextBlock>("Advice").Text="Рекомендуем для "+(gpu?"GPU":"CPU")+": "+Packages.Recommended(gpu).Title+".";
        if(hotkey==null || !dashboard.IsVisible || window.WindowState==WindowState.Minimized)return;
        ReadSystemLoad();
        if(Packages.Nvidia && !readingVram && !BenchmarkBusy && DateTime.UtcNow>=nextVram)ReadVideoMemory();
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [StructLayout(LayoutKind.Sequential)]
    struct PhysicalMemory
    {
        public uint Length,Load;
        public ulong Total,Free,PageTotal,PageFree,VirtualTotal,VirtualFree,ExtendedFree;
    }
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref PhysicalMemory memory);

    void ReadSystemLoad()
    {
        if(GetSystemTimes(out long idle,out long kernel,out long user))
        {
            long total=kernel+user,elapsed=total-lastTotal,busy=elapsed-(idle-lastIdle);
            if(lastTotal>0 && elapsed>0 && busy>=0 && busy<=elapsed)
            {
                double percent=100.0*busy/elapsed;
                Meter("Cpu",percent,percent.ToString("0")+" %");
            }
            lastIdle=idle;
            lastTotal=total;
        }
        else {lastTotal=0;Meter("Cpu",0,"—");}
        var memory=new PhysicalMemory {Length=(uint)Marshal.SizeOf(typeof(PhysicalMemory))};
        if(GlobalMemoryStatusEx(ref memory) && memory.Total>0 && memory.Free<=memory.Total)
            MemoryMeter("Ram",memory.Total/1073741824.0,memory.Free/1073741824.0);
        else Meter("Ram",0,"—");
    }

    async void ReadVideoMemory()
    {
        readingVram=true;
        nextVram=DateTime.UtcNow.AddSeconds(5);
        try
        {
            var info=await Task.Run(()=>Packages.ReadGpu());
            if(closing || !dashboard.IsVisible)return;
            if(info.total>0)MemoryMeter("Vram",info.total/1024.0,info.free/1024.0);
            else Meter("Vram",0,"—");
        }
        finally {readingVram=false;}
    }

    void MemoryMeter(string name,double total,double free)=>
        Meter(name,100*(total-free)/total,(total-free).ToString("0.0")+" / "+total.ToString("0.#")+" ГБ");

    void Meter(string name,double percent,string text)
    {
        Dash<ProgressBar>(name+"Bar").Value=percent;
        Dash<TextBlock>(name+"Value").Text=text;
    }
}
