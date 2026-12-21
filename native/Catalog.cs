using System;
using System.ComponentModel;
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
        public int Topic;
        public string Title {get;set;}
        public string Summary {get;set;}
        public string Details {get;set;}
        public bool Recommended {get;set;}
        public bool Installed {get;set;}
        public bool Active {get;set;}
        public bool Busy {get;set;}
        public bool Enabled {get;set;}
        public bool CanDelete=>Installed && !Active;
        public string ActionText=>Busy?(Model==null?"Отменить":"Приостановить"):
            !Installed?"Скачать":!Active?"Включить":Model==null?"Выключить":"";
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
    string hardware;
    void InitCatalog()
    {
        using var r=typeof(NativePanel).Assembly.GetManifestResourceStream("tiles");
        var resources=(ResourceDictionary)XamlReader.Load(r);
        window.Resources.MergedDictionaries.Add(resources);
        foreach(string name in new[]{"ModelList","TopicList"})
        {
            var list=Get<ItemsControl>(name);
            list.ItemTemplate=(DataTemplate)resources["PackageTile"];
            list.AddHandler(Button.ClickEvent,new RoutedEventHandler(TileClick));
        }
        Input("Search").TextChanged+=(s,e)=>Topics();
    }

    void Models()
    {
        var p=read().Active();
        bool gpu=WantsCuda;
        hardware=Packages.HardwareInfo;
        long runtime=(Packages.Cpu.Installed?0:Packages.Cpu.Size)+(gpu&&!Packages.Cuda.Installed?Packages.Cuda.Size:0);
        Label("Hardware",hardware+(runtime>0?$"\nПри первой загрузке: ещё {runtime/1000000} МБ для движка.":""));
        var recommended=Packages.Recommended(gpu);
        Get<ItemsControl>("ModelList").ItemsSource=Packages.Models.OrderByDescending(m=>m==recommended).Select(m=>new Tile{
            Model=m,Title=m.Title,Summary=m.SizeText+" · "+(m.Id.StartsWith("parakeet")?"Parakeet":"Whisper"),
            Details=m.Details(gpu)+"\n"+m.Url.Split(new[]{"/resolve/"},StringSplitOptions.None)[0],
            Installed=m.Installed && runtime==0,Active=m.Installed && runtime==0 && p.url==Profile.Local && p.model==m.Id &&
                p.acceleration==backends[Combo("Backend").SelectedIndex],
            Recommended=m==recommended,Enabled=true
        }).ToArray();
    }

    void Topics()
    {
        var enabled=read().profiles["Локально"].topics;
        string search=Input("Search").Text.Trim().ToLowerInvariant();
        if(search.Length>5)search=search.TrimEnd('а','я','и','ы','е','о','й');
        var rows=Lexicon.Names.Where(pair=>pair.Value.ToLowerInvariant().Contains(search) ||
            (search=="прав" && pair.Key==769013) || (search=="ит" && pair.Key==Lexicon.Tech))
            .Select(pair=>new Tile {
                Topic=pair.Key,Title=pair.Value,Installed=Lexicon.Installed(pair.Key),Active=enabled.Contains(pair.Key),
                Enabled=true,Summary=pair.Key==Lexicon.Tech?"Ustno · замены":"Викисловарь · ≈ "+Lexicon.Counts(pair.Key)+" статей",
                Details=(pair.Key==Lexicon.Tech?"IT-замены · MIT":"Подсказки для Whisper · CC BY-SA 4.0")+"\n"+Lexicon.Source(pair.Key)
            }).OrderByDescending(t=>t.Active).ThenByDescending(t=>t.Installed).ToArray();
        Label("TopicCount",$"Поиск по специальности · {rows.Length} из {Lexicon.Names.Count}");
        Get<ItemsControl>("TopicList").ItemsSource=rows;
    }

    async void TileClick(object sender,RoutedEventArgs e)
    {
        if(!(e.OriginalSource is Button b) || !(b.DataContext is Tile tile))return;
        if(tile.Busy){download?.Cancel();return;}
        if(download!=null){Label("Feedback","Дождитесь загрузки или приостановите её.");return;}
        var m=tile.Model;
        if(b.Name=="Delete")
        {
            if(!tile.CanDelete || MessageBox.Show(window,"Удалить с диска: "+tile.Title+"?","VoiceKey",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            try
            {
                if(m==null)Lexicon.Remove(tile.Topic);
                else if(read().profiles["Локально"].model!=m.Id || read().current=="API")File.Delete(m.Location);
                else {Label("Feedback","Сначала включите другую модель.");return;}
                Refresh();
            }
            catch(Exception ex){Label("Feedback",ex.Message);}
            return;
        }
        if(b.Name!="Action")return;
        var source=download=new CancellationTokenSource();
        var progress=new Progress<string>(v=>{if(download==source)tile.Update(v);});
        tile.Busy=true;
        tile.Update("Подготовка…");
        Combo("Backend").IsEnabled=Get<Button>("Save").IsEnabled=Input("Search").IsEnabled=false;
        try
        {
            if(m!=null)
            {
                await Packages.Cpu.Install(progress,source.Token);
                await m.Install(progress,source.Token);
                if(WantsCuda)await Packages.Cuda.Install(progress,source.Token);
            }
            else if(!tile.Installed)await Lexicon.Download(tile.Topic,source.Token,progress);
            source.Token.ThrowIfCancellationRequested();
            var json=new JavaScriptSerializer();
            var next=json.Deserialize<Settings>(json.Serialize(read()));
            var p=next.profiles["Локально"];
            if(m!=null)
            {
                next.current="Локально";
                p.model=m.Id;
                p.acceleration=backends[Combo("Backend").SelectedIndex];
                Switch("Remote").IsChecked=false;RemoteFields();
            }
            else p.topics=tile.Active?p.topics.Where(x=>x!=tile.Topic).ToArray():p.topics.Append(tile.Topic).Distinct().ToArray();
            apply(next);
            Label("Feedback",tile.Title+(tile.Active?" · выключено":" · включено"));
        }
        catch(Exception ex)
        {
            Label("Feedback",source.IsCancellationRequested?(m==null?"Загрузка отменена":"Загрузка приостановлена"):
                "Не удалось применить. "+ex.Message.Split('?')[0]);
        }
        finally {source.Dispose();download=null;if(!closing){Refresh();State();}}
    }
}
