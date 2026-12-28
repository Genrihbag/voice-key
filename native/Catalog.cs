using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

internal sealed class TransferProgress
{
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly string title;
    readonly long total,initial;
    readonly IProgress<string> progress;
    long last=-500;
    public TransferProgress(string title,long total,long initial,IProgress<string> progress)
    {this.title=title;this.total=total;this.initial=initial;this.progress=progress;}
    public void Report(long bytes)
    {
        if(progress==null || total<=0 || (clock.ElapsedMilliseconds-last<250 && bytes<total))return;
        last=clock.ElapsedMilliseconds;
        double rate=(bytes-initial)/Math.Max(.1,clock.Elapsed.TotalSeconds);
        string speed=rate<1000000?$"{rate/1000:0.#} КБ/с":$"{rate/1000000:0.#} МБ/с";
        long seconds=(long)Math.Ceiling((total-bytes)/Math.Max(1,rate));
        string time=rate<=0?"Оценка времени…":$"{speed} · ~{seconds/60}:{seconds%60:00}";
        progress.Report($"{title} · {bytes*100/total}% · {time}");
    }
}

internal sealed partial class NativePanel
{
    sealed class Tile : INotifyPropertyChanged
    {
        public Packages Model;
        public Packages[] Variants {get;set;}
        public bool HasVariants=>Variants?.Length>1;
        public Action<Tile> Changed;
        public Packages Variant
        {
            get=>Model;
            set
            {
                if(value==null || value==Model || Busy)return;
                Model=value;Changed(this);Update("");
            }
        }
        public int Topic;
        public string Title {get;set;}
        public string Summary {get;set;}
        public string Device {get;set;}
        public string Details {get;set;}
        public int Ram {get;set;}
        public int Vram {get;set;}
        public bool Heavy=>Ram>=6;
        public bool HasMemory=>Ram>0;
        public bool HasVram=>Vram>0;
        public bool Recommended {get;set;}
        public bool Installed {get;set;}
        public bool Active {get;set;}
        public CancellationTokenSource Transfer;
        public bool Busy=>Transfer!=null;
        public bool CanChoose=>!Busy;
        public bool Paused=>Model!=null && File.Exists(Model.Location+".part");
        public bool Enabled {get;set;}
        public bool CanDelete=>Installed && !Active;
        public bool Stopping;
        public string ActionText=>Stopping?"Останавливаю…":Busy?(Model==null?"Отменить":"Приостановить"):
            !Installed?(Paused?"Продолжить":"Скачать"):!Active?"Включить":Model==null?"Выключить":"";
        public string Progress {get;private set;}
        public double Percent {get;private set;}
        public event PropertyChangedEventHandler PropertyChanged;
        public void Update(string message)
        {
            Progress=message;
            var m=Regex.Match(message,@"(\d+)%");
            if(m.Success)Percent=int.Parse(m.Groups[1].Value);
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
        }
    }
    string hardware,device;
    readonly Dictionary<string,Tile> transfers=new Dictionary<string,Tile>();
    readonly SemaphoreSlim runtimeLock=new SemaphoreSlim(1);
    static string Id(Tile tile)=>tile.Model?.Title??"terms-"+tile.Topic;
    readonly Dictionary<string,Packages> selections=new Dictionary<string,Packages>();
    Tile VisibleTile(Tile tile)=>transfers.TryGetValue(Id(tile),out var busy)?busy:tile;
    Settings Snapshot()
    {
        var json=new JavaScriptSerializer();
        return json.Deserialize<Settings>(json.Serialize(read()));
    }
    void InitCatalog()
    {
        using var r=typeof(NativePanel).Assembly.GetManifestResourceStream("tiles");
        var resources=(ResourceDictionary)XamlReader.Load(r);
        window.Resources.MergedDictionaries.Add(resources);
        foreach(string name in new[]{"ModelList","TopicList","HubList"})
        {
            var list=Get<ItemsControl>(name);
            list.ItemTemplate=(DataTemplate)resources["PackageTile"];
            list.AddHandler(Button.ClickEvent,new RoutedEventHandler(TileClick));
        }
        Input("Search").TextChanged+=(s,e)=>FilterTopics();
        Input("Search").IsKeyboardFocusWithinChanged+=(s,e)=>Placeholder();
        Input("ModelSearch").TextChanged+=(s,e)=>{ResetHub();Models();};
        Input("ModelSearch").KeyDown+=(s,e)=>{
            if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;FindHub();}
        };
        Get<Button>("HubSearch").Click+=(s,e)=>FindHub();
        Combo("HubRepos").SelectionChanged+=(s,e)=>{
            if(Combo("HubRepos").SelectedItem is string repo)FindHub(repo);
        };
        Input("ModelSearch").IsKeyboardFocusWithinChanged+=(s,e)=>Placeholder("Model");
        Combo("ModelFilter").SelectionChanged+=(s,e)=>Models();
        Combo("ModelSort").SelectionChanged+=(s,e)=>Models();
        Get<ItemsControl>("RouterList").AddHandler(Button.ClickEvent,new RoutedEventHandler(RouterClick));
        Get<Button>("RouterConnect").Click+=async(s,e)=>{
            if(read().RouterConnected)
            {
                var button=(Button)s;
                button.IsEnabled=false;
                try
                {
                    var ids=await Providers.Models(Providers.OpenRouter,lifetime.Token);
                    if(closing || !read().RouterConnected)return;
                    if(ids.Length==0)throw new IOException("Пустой каталог.");
                    var next=Snapshot();
                    next.routerModels=ids;
                    apply(next);
                    if(ProviderId=="OpenRouter")SelectProvider();
                    Models();
                    if(Get<StackPanel>("FilesPage").Visibility==Visibility.Visible)ShowFiles();
                }
                catch(Exception){if(!closing)Label("Feedback","Не удалось обновить каталог OpenRouter.");}
                finally {button.IsEnabled=true;}
                return;
            }
            Page("Controls");
            Switch("Remote").IsChecked=true;
            bool same=ProviderId=="OpenRouter";
            Combo("Provider").SelectedIndex=0;
            RemoteFields();
            if(same && hotkey!=null)RefreshCloud();
            Get<ScrollViewer>("Scroll").ScrollToBottom();
        };
        Get<Button>("ConnectOnly").Click+=(s,e)=>ConnectRouter();
        Get<Button>("CudaButton").Click+=(s,e)=>Transfer(VisibleTile(new Tile{Model=Packages.Cuda,Title="Ускорение NVIDIA"}));
    }

    void Models()
    {
        var p=read().Active();
        bool gpu=WantsCuda;
        hardware=Packages.HardwareInfo;
        device=Engine.Device;
        Label("Hardware",hardware);
        CudaState();
        var recommended=Packages.Recommended(gpu);
        Placeholder("Model");
        var query=Input("ModelSearch").Text.Trim();
        int filter=Combo("ModelFilter").SelectedIndex,sort=Combo("ModelSort").SelectedIndex;
        bool installed=filter==1;
        string family=filter>=4?((ComboBoxItem)Combo("ModelFilter").SelectedItem).Content.ToString():"";
        var groups=Packages.Models.Where(m=>!results.Contains(m) && filter!=3 && m.Title.StartsWith(family,StringComparison.Ordinal) && (!installed || m.Available) &&
            (m.Title+" "+m.Id+" "+m.Precision).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)
            .GroupBy(m=>m.Title).ToArray();
        var cfg=read();
        bool connected=cfg.RouterConnected;
        Combo("ModelSort").IsEnabled=filter!=3;
        var online=RouterIds(cfg).Where(id=>(filter==0 || filter==3) &&
            ("OpenRouter "+id).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)
            .OrderBy(id=>id,StringComparer.OrdinalIgnoreCase).Select(id=>{
                bool voice=cfg.current=="OpenRouter" && p.model==id,file=cfg.fileModel==Settings.RouterPrefix+id;
                return new {Id=id,CanVoice=!voice,CanFile=!file,VoiceLabel=voice?"Диктовка ✓":"Для диктовки",FileLabel=file?"Файлы ✓":"Для файлов"};
            }).ToArray();
        bool showRouter=online.Length>0 || filter==3 && !connected;
        Get<ItemsControl>("RouterList").ItemsSource=online;
        Get<StackPanel>("RouterSection").Visibility=showRouter?Visibility.Visible:Visibility.Collapsed;
        Get<Button>("RouterConnect").Content=connected?"Обновить список":"Подключить";
        Get<TextBlock>("LocalHeading").Visibility=groups.Length>0 && showRouter?Visibility.Visible:Visibility.Collapsed;
        ShowHub();
        Get<TextBlock>("NoModels").Visibility=groups.Length==0 && !showRouter && hubStatus==""?Visibility.Visible:Visibility.Collapsed;
        Label("NoModels",installed && query==""?"Нет установленных моделей":"Ничего не найдено");
        var rows=groups.Select(group=>{
            var variants=group.ToArray();
            if(!selections.TryGetValue(group.Key,out var selected) || !variants.Contains(selected))
                selected=variants.FirstOrDefault(m=>p.model==m.Id && m.Available) ??
                    variants.FirstOrDefault(m=>m.Installed || File.Exists(m.Location+".part")) ?? variants[0];
            var tile=new Tile{Model=selected,Title=group.Key,Variants=variants,Changed=Describe,Enabled=true,
                Recommended=group.Key==recommended.Title};
            Describe(tile);
            var visible=VisibleTile(tile);
            if(variants.Contains(visible.Model))return visible;
            tile.Enabled=false;
            return tile;
        });
        Get<ItemsControl>("ModelList").ItemsSource=(sort==1?rows.OrderBy(t=>t.Title):
            sort==2?rows.OrderBy(t=>t.Model.Size):sort==3?rows.OrderByDescending(t=>t.Model.Size):
            rows.OrderByDescending(t=>t.Active).ThenByDescending(t=>t.Recommended)).ToArray();
    }

    static string[] RouterIds(Settings cfg)
    {
        if(!cfg.RouterConnected)return Array.Empty<string>();
        return (cfg.routerModels??Array.Empty<string>()).Append(cfg.profiles["OpenRouter"].model)
            .Where(id=>!string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
    }

    void ConnectRouter()
    {
        try
        {
            if(ProviderId!="OpenRouter")return;
            var next=Snapshot();
            if(!(Combo("CloudModel").SelectedItem is string id))throw new ArgumentException("Сначала загрузите список моделей.");
            if(!next.RouterConnected)next.profiles["OpenRouter"]=new Profile{url=Providers.OpenRouter,model=id,protocol="http"};
            var key=Get<PasswordBox>("Password").Password.Trim();
            if(key!="")next.profiles["OpenRouter"].SetKey(key);
            if(!next.RouterConnected)throw new ArgumentException("Введите ключ OpenRouter.");
            next.routerModels=Combo("CloudModel").Items.Cast<string>().ToArray();
            apply(next);
            Switch("Remote").IsChecked=next.current!="Локально";
            Combo("Provider").SelectedIndex=next.current=="Hugging Face"?1:next.current=="API"?2:0;
            SelectProvider();
            Combo("ModelFilter").SelectedIndex=3;
            Models();Page("Models");
        }
        catch(Exception ex){Label("Feedback",ex.Message);}
    }

    void RouterClick(object sender,RoutedEventArgs e)
    {
        if(!(e.OriginalSource is Button b) || !(b.Tag is string id))return;
        try
        {
            var next=Snapshot();
            if(!RouterIds(next).Contains(id))return;
            if(b.Name=="ForFile")
            {
                if(FileBusy)throw new InvalidOperationException("Сначала завершите обработку файла.");
                next.fileModel=Settings.RouterPrefix+id;
                apply(next);
            }
            else if(b.Name=="ForVoice")
            {
                var mode=next.profiles["Локально"];
                string timing=mode.protocol=="ws"?"по фразам во время записи":"после остановки записи";
                if(MessageBox.Show(window,"Отправлять диктовку в OpenRouter "+timing+"? Возможна оплата каждого запроса.",
                    id,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                next.current="OpenRouter";
                next.Active().model=id;
                next.Active().protocol=mode.protocol;
                next.Active().liveIntervalMs=mode.LiveInterval;
                apply(next);
                Switch("Remote").IsChecked=true;
                Combo("Provider").SelectedIndex=0;
                SelectProvider();
            }
            Models();State();
        }
        catch(Exception ex){Label("Feedback",ex.Message);}
    }

    void Describe(Tile t)
    {
        var m=t.Model;
        selections[m.Title]=m;
        var p=read().Active();
        t.Installed=m.Available;
        t.Active=t.Installed && p.url==Profile.Local && p.model==m.Id;
        t.Summary=m.SizeText+" · "+m.Precision+(m.Tiny?(Packages.Vad.Installed?"":" + 2 МБ VAD"):m==Packages.Giga?
            (!Packages.Ort.Installed?" + 78 МБ ONNX":""):!Packages.Cpu.Installed?" + 9 МБ движок":"");
        t.Device=t.Active && device!=""?"Сейчас: "+device:m.CpuOnly?"CPU":"CPU · GPU";
        (t.Ram,t.Vram,t.Details)=m.Requirements();
    }

    void CudaState()
    {
        var cuda=Packages.Cuda;
        bool selected=Combo("Backend").SelectedIndex==1;
        Get<DockPanel>("CudaRow").Visibility=Packages.Nvidia || selected?Visibility.Visible:Visibility.Collapsed;
        bool busy=transfers.TryGetValue(cuda.Title,out var tile);
        var button=Get<Button>("CudaButton");
        bool missing=selected && !cuda.Installed;
        button.Visibility=busy || (Packages.Nvidia && !cuda.Installed)?Visibility.Visible:Visibility.Collapsed;
        button.Content=busy?tile.ActionText:File.Exists(cuda.Location+".part")?"Продолжить":selected?"Скачать и включить":"Скачать";
        Label("CudaTitle",!Packages.Nvidia?"Драйвер NVIDIA не найден":missing?"Для работы на GPU нужна CUDA":"Ускорение NVIDIA · CUDA");
        Label("CudaInfo",busy?tile.Progress:!Packages.Nvidia?"Пока используется CPU.":
            missing?cuda.SizeText+" · до установки используется CPU":
            cuda.Installed?"Установлено · Whisper и Parakeet":cuda.SizeText+" · для Whisper и Parakeet");
        var progress=Get<ProgressBar>("CudaProgress");
        progress.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        if(busy)progress.Value=tile.Percent;
    }

    Tile[] topics=Array.Empty<Tile>();
    void Topics()
    {
        var enabled=read().profiles["Локально"].topics;
        topics=Lexicon.Names
            .Select(pair=>VisibleTile(new Tile {
                Topic=pair.Key,Title=pair.Value,Installed=Lexicon.Installed(pair.Key),Active=enabled.Contains(pair.Key),
                Enabled=true,Summary=pair.Key==Lexicon.Tech?"Ustno · замены":"Викисловарь · ≈ "+Lexicon.Counts(pair.Key)+" статей",
                Details=(pair.Key==Lexicon.Tech?"IT-замены · MIT":"Подсказки для Whisper и TinyASR · CC BY-SA 4.0")+"\n"+Lexicon.Source(pair.Key)
            })).OrderByDescending(t=>t.Active).ThenByDescending(t=>t.Installed).ToArray();
        FilterTopics();
    }
    void Placeholder(string prefix="")
    {
        var box=Input(prefix+"Search");
        Get<TextBlock>(prefix+"Placeholder").Visibility=!box.IsKeyboardFocusWithin && box.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    }
    void FilterTopics()
    {
        string search=Input("Search").Text.Trim().ToLowerInvariant();
        Placeholder();
        if(search.Length>=5)search=Regex.Replace(search,@"(ия|ика|ура|ина|ая|ство|о|а)$","");
        var rows=topics.Where(t=>t.Title.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0 ||
            (search=="прав" && t.Topic==769013) || (search=="ит" && t.Topic==Lexicon.Tech)).ToArray();
        Label("TopicCount",$"Поиск по специальности · {rows.Length} из {Lexicon.Names.Count}");
        Get<TextBlock>("NoMatches").Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        Get<ItemsControl>("TopicList").ItemsSource=rows;
    }

    void TileClick(object sender,RoutedEventArgs e)
    {
        if(!(e.OriginalSource is Button b) || !(b.DataContext is Tile tile))return;
        var m=tile.Model;
        if(b.Name=="Delete")
        {
            if(!tile.CanDelete || MessageBox.Show(window,"Удалить с диска: "+tile.Title+"?","VoiceKey",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            try
            {
                if(m==null)Lexicon.Remove(tile.Topic);
                else if(read().profiles["Локально"].model!=m.Id || read().current!="Локально")File.Delete(m.Location);
                else {Label("Feedback","Сначала включите другую модель.");return;}
                Refresh();
            }
            catch(Exception ex){Label("Feedback",ex.Message);}
            return;
        }
        if(b.Name!="Action")return;
        Transfer(tile);
    }
    async void Transfer(Tile tile)
    {
        var id=Id(tile);
        if(transfers.TryGetValue(id,out var running))
        {
            if(running.Stopping)return;
            running.Stopping=true;
            var old=running.Transfer;
            running.Update("Останавливаю…");
            if(running.Model==Packages.Cuda)CudaState();
            await Task.Run(()=>{try{old.Cancel();}catch(ObjectDisposedException){}});
            return;
        }
        var m=tile.Model;
        var source=tile.Transfer=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        transfers.Add(id,tile);
        var progress=new Progress<string>(v=>{
            if(tile.Transfer!=source || tile.Stopping || source.IsCancellationRequested)return;
            tile.Update(v);
            if(m==Packages.Cuda)CudaState();
        });
        tile.Update("Подготовка…");
        if(m==Packages.Cuda)CudaState();
        try
        {
            if(m==Packages.Cuda)
                await Task.Run(()=>m.Install(progress,source.Token));
            else if(m==Packages.Giga)
            {
                foreach(var asset in new[]{Packages.Ort,Packages.Frontend,Packages.Tokens,m})
                    await Task.Run(()=>asset.Install(progress,source.Token));
            }
            else if(m!=null)
            {
                await runtimeLock.WaitAsync(source.Token);
                try {await Task.Run(()=>(m.Tiny?Packages.Vad:Packages.Cpu).Install(progress,source.Token));}
                finally {runtimeLock.Release();}
                await Task.Run(()=>m.Install(progress,source.Token));
                m.Remember();
            }
            else if(!tile.Installed)await Lexicon.Download(tile.Topic,source.Token,progress);
            source.Token.ThrowIfCancellationRequested();
            var next=Snapshot();
            var p=next.profiles["Локально"];
            if(m==Packages.Cuda)
            {
                bool enable=Combo("Backend").SelectedIndex==1 && Packages.Nvidia;
                if(enable)p.acceleration="cuda";
                if(enable || (p.acceleration=="auto" && next.current=="Локально"))apply(next);
                Label("Feedback",enable?"CUDA установлена. Для Whisper и Parakeet выбран GPU.":"Ускорение NVIDIA установлено");
                return;
            }
            if(m!=null)
            {
                if(string.IsNullOrEmpty(next.fileModel))next.fileModel=Packages.Model(p).Available?p.model:m.Id;
                if(!tile.Installed && Packages.Ready(next.Active()))
                {
                    if(string.IsNullOrEmpty(read().fileModel))apply(next);
                    Label("Feedback",tile.Title+" · установлено");
                    return;
                }
                next.current="Локально";
                p.model=m.Id;
                if(p.acceleration=="cuda" && !Packages.Cuda.Installed)p.acceleration="auto";
            }
            else p.topics=tile.Active?p.topics.Where(x=>x!=tile.Topic).ToArray():p.topics.Append(tile.Topic).Distinct().ToArray();
            apply(next);
            if(m!=null){Switch("Remote").IsChecked=false;RemoteFields();}
            Label("Feedback",tile.Title+(tile.Active?" · выключено":" · включено"));
        }
        catch(Exception ex)
        {
            Label("Feedback",source.IsCancellationRequested?(m==null?"Загрузка отменена":"Загрузка приостановлена"):
                "Не удалось применить. "+ex.Message.Split('?')[0]);
        }
        finally
        {
            transfers.Remove(id);
            tile.Transfer=null;
            source.Dispose();
            if(!closing){Refresh();State();if(Get<StackPanel>("FilesPage").Visibility==Visibility.Visible)ShowFiles();}
        }
    }
}
