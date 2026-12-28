using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class VoiceKey : ApplicationContext
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
    static Icon Mark(Color color)
    {
        using var bitmap=new Bitmap(32,32);
        using(var g=Graphics.FromImage(bitmap))
        using(var pen=new Pen(color,3){StartCap=LineCap.Round,EndCap=LineCap.Round})
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.MidnightBlue,0,0,32,32);
            int x=6;
            foreach(int h in new[]{3,7,10,5,2}) {g.DrawLine(pen,x,16-h,x,16+h);x+=5;}
        }
        var raw=bitmap.GetHicon();
        try {return (Icon)Icon.FromHandle(raw).Clone();}
        finally {DestroyIcon(raw);}
    }

#if NATIVE
    static Icon TrayIcon(string name)
    {
        using var s=typeof(VoiceKey).Assembly.GetManifestResourceStream(name+".ico");
        using var icon=new Icon(s,SystemInformation.SmallIconSize);
        return (Icon)icon.Clone();
    }
    readonly Icon idle=TrayIcon("VoiceKey"),recording=TrayIcon("Recording"),processing=TrayIcon("Processing");
#else
    readonly Icon idle=Mark(Color.White),recording=Mark(Color.OrangeRed),processing=Mark(Color.Gold);
#endif
    readonly Control ui=new Control();
    readonly NotifyIcon tray=new NotifyIcon();
    readonly SoundPlayer signal=new SoundPlayer(typeof(VoiceKey).Assembly.GetManifestResourceStream("bubble.wav"));
#if NATIVE
    const string ShowEvent=@"Local\VoiceKey-Show";
    readonly EventWaitHandle showEvent=new EventWaitHandle(false,EventResetMode.AutoReset,ShowEvent);
    readonly RegisteredWaitHandle showListener;
    readonly NativePanel panel;
    readonly CursorStatus cursorStatus=new CursorStatus();
#else
    readonly WebPanel panel;
#endif
    readonly Hotkey hotkey;
    readonly ToolStripMenuItem copy=new ToolStripMenuItem("Скопировать последнюю диктовку");
    readonly ToolStripMenuItem review=new ToolStripMenuItem("Скопировать Final"){Visible=false};
    volatile Settings settings=Settings.Load();
    volatile string status="Готов к диктовке";
    sealed class Job
    {
        public readonly Destination target=new Destination();
        public readonly CancellationTokenSource cancel=new CancellationTokenSource();
        public readonly ManualResetEvent stop=new ManualResetEvent(false);
        public readonly Stopwatch elapsed=Stopwatch.StartNew();
        public readonly DateTime started=DateTime.Now;
        public string time=>started.ToString("HH:mm:ss");
        public readonly Settings cfg;
        public string text="";
        public int written;
        public bool done, manual, inserting, failed, notified;
        public bool Pending=>done && !inserting && text.Length>written;
        public Job(Settings cfg){this.cfg=cfg;}
    }

    readonly List<Job> jobs=new List<Job>();
    readonly SemaphoreSlim microphone=new SemaphoreSlim(1);
#if !NATIVE
    readonly Indicator indicator=new Indicator();
#endif
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer {Interval=400};
    readonly ToolStripMenuItem waiting=new ToolStripMenuItem("Ожидают вставки");
    Job current;
    Task previous=Task.CompletedTask;
    bool delivering;
    bool deliveryRequested;
    string last="";
    bool quitting;

    VoiceKey(bool background)
    {
        ui.CreateControl();
        signal.Load();
        hotkey=new Hotkey(ui,settings.key,Press,Cancel);
#if NATIVE
        panel=new NativePanel(hotkey,()=>settings, cfg=>{
#else
        panel=new WebPanel(()=>settings, cfg=>{
#endif
            bool saved=false;
            ui.Invoke(new Action(()=>{
#if NATIVE
                // In-flight dictations already hold their own settings snapshot.
                if((hotkey.Down || current!=null) && cfg.key!=hotkey.Key)return;
#else
                if(jobs.Any(j=>!j.done) || hotkey.Down)return;
#endif
                cfg.Save();
                settings=cfg;
                hotkey.Key=cfg.key;
#if NATIVE
                Engine.Prepare(cfg.Active());
                Refresh();
#endif
                saved=true;
            }));
            if(!saved)throw new ArgumentException("Сначала заверши диктовку.");
        },()=>status);
        var menu=new ContextMenuStrip();
#if NATIVE
        menu.Items.Add("Настройки VoiceKey",null,(s,e)=>OpenSettings(true));
#else
        menu.Items.Add("Настройки VoiceKey",null,(s,e)=>Open());
#endif
        var pause=new ToolStripMenuItem("Приостановить"){CheckOnClick=true};
        pause.CheckedChanged+=(s,e)=>{
            hotkey.Paused=pause.Checked;
            if(pause.Checked)Cancel();
            Refresh();
        };
        menu.Items.Add(pause);
        copy.Enabled=false;
        copy.Click+=(s,e)=>{try {Destination.CopyLocal(last);} catch {Warn("Буфер обмена занят.");}};
        menu.Items.Add(copy);
        review.Click+=(s,e)=>{try {Destination.CopyLocal((string)review.Tag);} catch {Warn("Буфер обмена занят.");}};
        menu.Items.Add(review);
        menu.Items.Add(waiting);
        menu.Opening+=(s,e)=>BuildWaitingMenu();
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход",null,(s,e)=>{
            quitting=true;
            foreach(var j in jobs.Where(j=>!j.done)){j.cancel.Cancel();j.stop.Set();}
            if(jobs.All(j=>j.done) && !delivering)ExitThread();
        });
#if NATIVE
        tray.MouseClick+=(s,e)=>{
            if(e.Button==MouseButtons.Left)Open();
            if(e.Button==MouseButtons.Right){
                BuildWaitingMenu();
                panel.ShowTray(menu);
            }
        };
#else
        tray.ContextMenuStrip=menu;
        tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left) Open();};
#endif
        timer.Tick+=(s,e)=>Pump();
        Ready();
        tray.Visible=true;
#if NATIVE
        Engine.Prepare(settings.Active());
        showListener=ThreadPool.RegisterWaitForSingleObject(showEvent,(s,t)=>{
            try {ui.BeginInvoke(new Action(Open));}catch(InvalidOperationException){}
        },null,Timeout.Infinite,false);
        panel.CanStartFile=()=>!quitting && !hotkey.Down && jobs.All(j=>j.done);
        panel.CopyPending=()=>CopyRemainder(jobs.FirstOrDefault(j=>j.Pending && j.notified));
        panel.CanUpdate=()=>!quitting && !hotkey.Down && jobs.All(j=>j.done) && !delivering && !panel.FileBusy && !panel.BenchmarkBusy && !panel.Exporting;
        panel.HasPending=()=>jobs.Any(j=>j.Pending);
        panel.ExitForUpdate=()=>{
            quitting=true;
            ui.BeginInvoke(new Action(ExitThread));
        };
        if(!background)ui.BeginInvoke(new Action(Open));
#else
        if(!File.Exists(Path.Combine(Settings.Folder,"settings.json"))) ui.BeginInvoke(new Action(Open));
#endif
    }

    void Open()=>OpenSettings(false);
    void OpenSettings(bool settingsPage)
    {
#if NATIVE
        try {panel.Open(settingsPage);}
#else
        try {panel.Open();}
#endif
        catch(Exception e){Warn("Не удалось открыть настройки: "+e.Message);}
    }
    void State(string message,Icon icon)
    {
        if(status==message && tray.Icon==icon)return;
        status=message;
        if(tray.Icon!=icon)tray.Icon=icon;
        tray.Text="VoiceKey · "+message;
    }
    void Ready()=>State(hotkey.Paused?"На паузе":"Готов к диктовке",idle);
    void Warn(string message)=>tray.ShowBalloonTip(4000,"VoiceKey",message,ToolTipIcon.Warning);
    void Signal()
    {
        if(settings.sounds)signal.Play();
    }
    void Refresh()
    {
        hotkey.Active=jobs.Any(j=>!j.done && !j.cancel.IsCancellationRequested);
#if NATIVE
        cursorStatus.Update(settings.cursorStatus && !quitting && !hotkey.Paused,current!=null,hotkey.Active);
#endif
        foreach(var job in jobs)
        {
            bool here=job.target.Here();
            if(job.Pending && (job.target.RequiresManual || job.elapsed.Elapsed.TotalSeconds>=120))
                job.manual=true;
            if(job.Pending && !job.notified && !quitting && (!here || job.manual || job.elapsed.Elapsed.TotalSeconds>=3))
            {
                job.notified=true;
                Warn(job.manual?"Текст готов. Скопируйте остаток в VoiceKey.":"Текст готов. Вернитесь в исходное поле или скопируйте остаток в VoiceKey.");
            }
        }
#if NATIVE
        var pending=jobs.FirstOrDefault(j=>j.Pending && j.notified);
        panel.PendingStatus(pending==null?"":pending.time+" · Текст ждёт вставки");
#endif
        timer.Enabled=jobs.Any(j=>!j.done || !j.manual || j.elapsed.Elapsed.TotalSeconds<4);
        if(jobs.Count==0 || hotkey.Paused || quitting)
        {
            Ready();
#if !NATIVE
            indicator.Hide();
#endif
            return;
        }
        var active=current??jobs.FirstOrDefault(j=>!j.done)??jobs.Last();
        string count=jobs.Count>1?" · Всего: "+jobs.Count:"";
        string label=current!=null?"Слушаю":!active.done?"Распознаю":active.inserting?"Вставляю":
            active.manual?"Остаток в трее":"Вернись в поле ввода";
        if(!active.done)label+=" · "+(int)active.elapsed.Elapsed.TotalSeconds+" с";
        State(label+count,current!=null?recording:processing);
#if !NATIVE
        if(settings.indicator && (!active.done || active.elapsed.Elapsed.TotalSeconds<4))
            indicator.UpdateBadge(status,current!=null?Color.Coral:Color.Gold);
        else indicator.Hide();
#endif
    }
    void CopyRemainder(Job job)
    {
        if(job==null || !jobs.Contains(job) || !job.Pending)return;
        try {Destination.CopyLocal(job.text.Substring(job.written));jobs.Remove(job);Refresh();}
        catch {Warn("Буфер обмена занят.");}
    }
    void BuildWaitingMenu()
    {
        waiting.DropDownItems.Clear();
        foreach(var j in jobs.Where(j=>j.Pending))
        {
            var item=waiting.DropDownItems.Add(j.time+" · скопировать остаток ("+(j.text.Length-j.written)+")");
            item.Click+=(s,e)=>CopyRemainder(j);
        }
        waiting.Enabled=waiting.DropDownItems.Count>0;
    }
    void Cancel()
    {
        var job=current??jobs.LastOrDefault(j=>!j.done);
        if(job==null)return;
        job.cancel.Cancel();
        job.stop.Set();
        current=null;
        Refresh();
    }
    void Press(bool down)
    {
        if(current!=null)
        {
            if(current.cfg.hold?!down:down)
            {
                current.stop.Set();
                current.elapsed.Restart();
                current=null;
                Refresh();
            }
            return;
        }
        if(!down || quitting || hotkey.Paused)return;
#if NATIVE
        if(panel.FileBusy){Warn("Дождитесь окончания обработки файла.");return;}
        if(panel.BenchmarkBusy){Warn("Дождитесь окончания теста скорости или отмените его.");return;}
        if(!Packages.Ready(settings.Active())){Warn("Открой VoiceKey и скачай модель.");Open();return;}
#endif
        if(jobs.Count>=8){Warn("Очередь заполнена. Забери готовые тексты из трея.");return;}
        var job=current=new Job(settings);
        jobs.Add(job);
        var turn=previous;
        if(turn.IsCompleted)turn=Task.CompletedTask;
        previous=Task.WhenAll(turn,Dictate(job,turn));
        Refresh();
        Signal();
    }

    async Task Dictate(Job j,Task turn)
    {
        var token=j.cancel.Token;
        void Capture(Action<byte[]> send)
        {
            microphone.Wait(token);
            try {Microphone.Capture(j.cfg.device,j.stop,send);}
            finally {microphone.Release();}
        }
        void Publish(string value,bool final,string alternative)
        {
            if(token.IsCancellationRequested)return;
            if(final && !string.IsNullOrWhiteSpace(alternative))
            {
                review.Tag=alternative;
                review.Text="Скопировать Final · "+j.time;
                review.Visible=true;
            }
            if(final && !value.StartsWith(j.text,StringComparison.Ordinal))
            {
                j.manual=true;
                j.written=0;
                j.notified=true;
                Warn("Сервер изменил текст. Полная версия доступна в трее.");
            }
            j.text=final?value:j.text+value;
            last=j.text;
#if NATIVE
            if(final)panel.Remember(j.text,j.started,"Диктовка",j.cfg.Active());
#endif
            copy.Enabled=last.Length>0;
            if(delivering)deliveryRequested=true;
            else Pump();
        }
        try
        {
#if NATIVE
            bool correct=j.cfg.Active().protocol=="ws"?j.cfg.liveProofreading:j.cfg.proofreading;
            var correction=correct?new Proofreader.Stream():null;
            bool completeWords=j.cfg.Active().url==Profile.Local && Packages.Model(j.cfg.Active()).Tiny;
#endif
            await Task.Run(()=>Speech.Run(j.cfg.Active(),Capture,j.stop,(text,final,alternative)=>{
#if NATIVE
                if(correction!=null)text=correction.Push(text,final,completeWords);
#endif
                ui.Invoke(new Action(()=>Publish(text,final,alternative)));
            },token,turn));
        }
        catch(Exception e)
        {
            j.failed=true;
            if(!token.IsCancellationRequested && !quitting)
                Warn(e is InvalidOperationException || e is IOException ? e.Message :
                    "Нет ответа от сервера. Проверь подключение в настройках.");
        }
        finally
        {
            if(current==j)current=null;
            j.done=true;
            j.elapsed.Restart();
            j.stop.Dispose();
            j.cancel.Dispose();
            if(token.IsCancellationRequested || quitting)jobs.Remove(j);
            Refresh();
            Pump();
        }
    }

    async void Pump()
    {
        if(delivering)return;
        delivering=true;
        try
        {
            foreach(var j in jobs.ToArray())
            {
                if(!jobs.Contains(j) || j.cancel.IsCancellationRequested || quitting)continue;
                if(j.text.Length>j.written)
                {
                    if(j.manual || hotkey.Paused || !j.target.Here() || Destination.ModifierHeld())continue;
                    bool space=j.written==0 && await j.target.NeedsSpace(j.text);
                    if(!await j.target.CanInsert() || !jobs.Contains(j) || j.manual || quitting ||
                       hotkey.Paused || j.cancel.IsCancellationRequested || !j.target.Here() || Destination.ModifierHeld())continue;
                    var end=j.text.Length;
                    j.inserting=true;
                    try
                    {
                        await j.target.Insert((space?" ":"")+j.text.Substring(j.written),j.cfg.output);
                        j.written=end;
                    }
                    catch(Exception)
                    {
                        j.manual=true;
                        j.notified=true;
                        Warn("Не удалось вставить. Забери остаток из меню VoiceKey в трее.");
                    }
                    finally {j.inserting=false;}
                }
                if(j.done && !j.manual && j.written==j.text.Length)
                {
                    jobs.Remove(j);
#if !NATIVE
                    if(j.written>0 && !j.failed && !quitting)Signal();
#endif
                }
            }
        }
        finally
        {
            delivering=false;
            Refresh();
            if(quitting && jobs.All(j=>j.done))ExitThread();
            else if(deliveryRequested && !quitting)
            {
                deliveryRequested=false;
                ui.BeginInvoke(new Action(Pump));
            }
        }
    }

    protected override void ExitThreadCore()
    {
#if NATIVE
        showListener.Unregister(null);
        showEvent.Dispose();
        cursorStatus.Dispose();
        panel.Dispose();
        Engine.Close();
#endif
#if !NATIVE
        indicator.Dispose();
        panel.Dispose();
#endif
        timer.Dispose();microphone.Dispose();
        hotkey.Dispose();tray.Visible=false;tray.Dispose();
        signal.Dispose();idle.Dispose();recording.Dispose();processing.Dispose();ui.Dispose();
        base.ExitThreadCore();
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if(args.Length>0 && args[0]=="--check")return Probe.Run(args);
            bool background=args.Length==1 && args[0]=="--startup";
            using var mutex=new Mutex(true,@"Local\VoiceKey-Dictation",out bool first);
            if(!first)
            {
#if NATIVE
                if(background)return 0;
                if(EventWaitHandle.TryOpenExisting(ShowEvent,out var existing))
                {
                    using(existing)existing.Set();
                    return 0;
                }
#endif
                MessageBox.Show("VoiceKey уже работает. Нажми на значок волны в трее.");
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new VoiceKey(background));
            return 0;
        }
        catch(Exception e)
        {
            if(args.Length==0)MessageBox.Show(e.Message,"VoiceKey");
            else Console.Error.WriteLine(e);
            return 1;
        }
    }
}
