using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;

internal sealed partial class NativePanel
{
    sealed class Transcript
    {
        public string Text {get;}
        public DateTime Time {get;}
        public string Source {get;}
        public string Model {get;}
        public string Original {get;set;}="";
        public string Fingerprint {get;set;}="";
        public int Revision {get;set;}=1;
        public bool HasOriginal=>Original!="";
        public string Caption=>Time.ToString("dd.MM.yyyy   HH:mm:ss")+(Model==""?"":"   ·   "+Model);
        public override string ToString()=>"Версия "+Revision+"   ·   "+Caption;
        public string Preview=>Text.Substring(0,Math.Min(160,Text.Length)).Replace('\r',' ').Replace('\n',' ')+(Text.Length>160?"…":"");
        public Transcript(string text,DateTime time,string source,string model="")
        {Text=text;Time=time;Source=source??"";Model=model;}
    }

    static string ModelName(Profile p)
    {
        if(p.url!=Profile.Local)
            return (p.url==Providers.OpenRouter?"OpenRouter":p.url==Providers.HuggingFace?"Hugging Face":"API")+" · "+p.model;
        var m=Packages.Model(p);
        return m.Title+" · "+m.Precision;
    }

    // Older encrypted histories start directly with a length-prefixed UTF-8 string.
    const int HistoryMarker=-1;
    static List<Transcript> LoadHistory(string path)
    {
        var rows=new List<Transcript>();
        byte[] encrypted;
        try {encrypted=File.ReadAllBytes(path);}
        catch(FileNotFoundException){return rows;}
        catch(DirectoryNotFoundException){return rows;}
        using(var stream=new MemoryStream(ProtectedData.Unprotect(encrypted,null,DataProtectionScope.CurrentUser)))
        using(var reader=new BinaryReader(stream))
        {
            bool versioned=stream.Length>=5 && reader.ReadInt32()==HistoryMarker && reader.ReadByte()==255;
            if(!versioned)stream.Position=0;
            while(stream.Position<stream.Length)
            {
                string text=reader.ReadString();
                var time=DateTime.FromBinary(reader.ReadInt64());
                string source=reader.ReadString(),original=reader.ReadString();
                var row=new Transcript(text,time,source,versioned?reader.ReadString():""){Original=original};
                if(versioned){row.Fingerprint=reader.ReadString();row.Revision=reader.ReadInt32();}
                rows.Add(row);
            }
        }
        return rows;
    }

    static void SaveHistory(string path,List<Transcript> rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=path+".tmp";
        if(rows.Count==0){File.Delete(tmp);File.Delete(path);return;}
        using(var stream=new MemoryStream())
        {
            using(var writer=new BinaryWriter(stream))
            {
                writer.Write(HistoryMarker);
                writer.Write((byte)255);
                foreach(var row in rows)
                {
                    writer.Write(row.Text);
                    writer.Write(row.Time.ToBinary());
                    writer.Write(row.Source);
                    writer.Write(row.Original);
                    writer.Write(row.Model);
                    writer.Write(row.Fingerprint);
                    writer.Write(row.Revision);
                }
            }
            var bytes=ProtectedData.Protect(stream.ToArray(),null,DataProtectionScope.CurrentUser);
            try
            {
                File.WriteAllBytes(tmp,bytes);
                if(File.Exists(path))File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            }
            finally {File.Delete(tmp);}
        }
    }

    public static void CheckHistory(string tempDirectory)
    {
        var now=DateTime.UtcNow;
        if(Expired(now.AddDays(-365),now,0) || Expired(now.AddDays(-29),now,30) ||
           !Expired(now.AddDays(-30),now,30) || Expired(now.AddDays(-31),now,90))
            throw new Exception("History retention boundary");
        string path=Path.Combine(tempDirectory,Guid.NewGuid().ToString("N")+".dat");
        var sample=new Transcript("Проверка\nVoiceKey",new DateTime(2026,1,2,3,4,5),"файл.ogg","GigaAM"){Original=Guid.NewGuid().ToString("N")};
        try
        {
            using(var legacy=new MemoryStream())
            {
                using(var writer=new BinaryWriter(legacy))
                {
                    writer.Write(sample.Text);writer.Write(sample.Time.ToBinary());
                    writer.Write(sample.Source);writer.Write(sample.Original);
                }
                File.WriteAllBytes(path,ProtectedData.Protect(legacy.ToArray(),null,DataProtectionScope.CurrentUser));
            }
            var rows=LoadHistory(path);
            rows.Add(sample);
            SaveHistory(path,rows);
            var loaded=LoadHistory(path);
            if(loaded.Count!=2 || loaded[0].Model!="" || loaded[1].Model!=sample.Model ||
               loaded.Any(r=>r.Text!=sample.Text || r.Time!=sample.Time || r.Source!=sample.Source || r.Original!=sample.Original) ||
               System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(sample.Text))
                throw new Exception("History round trip failed");
            loaded.Clear();
            SaveHistory(path,loaded);
            if(File.Exists(path) || LoadHistory(path).Count!=0)throw new Exception("History clear failed");
        }
        finally {File.Delete(path);}
        string folder=Path.Combine(tempDirectory,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var rows=new List<Transcript>();
            string file=Path.Combine(folder,"sample.wav");
            foreach(var content in new[]{"one","one","two"})
            {
                File.WriteAllText(file,content);
                var entry=new Transcript(content,now,"sample.wav","Model "+rows.Count);
                AttachOriginal(rows,entry,file,folder,CancellationToken.None);
                rows.Add(entry);
            }
            SaveHistory(path,rows);
            var groups=GroupHistory(LoadHistory(path));
            if(groups.Length!=2 || groups[1].Length!=2 || groups[1][0].Revision!=2 ||
               groups[1][0].Model!="Model 1" || rows[0].Original!=rows[1].Original || rows[1].Original==rows[2].Original)
                throw new Exception("File version grouping");
            var first=rows[0];
            rows.RemoveAt(0);
            DeleteUnused(folder,new[]{first},rows);
            if(!OriginalStore.Exists(folder,first.Original))throw new Exception("Shared archive lost");
            rows.RemoveAt(0);
            DeleteUnused(folder,new[]{first},rows);
            if(OriginalStore.Exists(folder,first.Original) || !OriginalStore.Exists(folder,rows[0].Original))
                throw new Exception("Archive lifetime");
        }
        finally {File.Delete(path);Directory.Delete(folder,true);}
    }

    StackPanel historyView;
    TextBlock historyMessage;
    Button clearHistory,moreHistory;
    ItemsControl historyList;
    const int HistoryBatch=20;
    readonly System.Windows.Threading.DispatcherTimer retention=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromHours(1)};
    int historyLimit;
    List<Transcript> history;
    Task historyWork;
    string historyError="";
    public bool Exporting {get;private set;}
    static string Originals=>Path.Combine(Settings.Folder,"originals");

    static bool Expired(DateTime time,DateTime now,int days)=>
        (days==7 || days==30 || days==90) && time.ToUniversalTime()<=now.ToUniversalTime().AddDays(-days);

    void CheckRetention()
    {
        if(!closing && !Exporting && read().historyDays>0)QueueHistory();
    }

    static void FitHistoryRow(ToggleButton toggle)
    {
        if(toggle.ActualWidth<=0 || !(toggle.DataContext is Transcript row))return;
        var line=new TextBlock{Text=row.Preview,FontFamily=toggle.FontFamily,FontSize=toggle.FontSize,FontWeight=toggle.FontWeight};
        line.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        bool clipped=row.Text!=row.Preview || line.DesiredSize.Width>toggle.ActualWidth;
        if(!clipped)toggle.IsChecked=false;
        toggle.IsEnabled=clipped;
    }

    static void HistoryRowLoaded(object sender,RoutedEventArgs e)
    {
        var toggle=(ToggleButton)sender;
        toggle.SizeChanged-=HistoryRowResized;
        toggle.SizeChanged+=HistoryRowResized;
        toggle.DataContextChanged-=HistoryVersionChanged;
        toggle.DataContextChanged+=HistoryVersionChanged;
        FitHistoryRow(toggle);
    }
    static void HistoryVersionChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        var toggle=(ToggleButton)sender;
        toggle.IsChecked=false;
        FitHistoryRow(toggle);
    }
    static void HistoryRowResized(object sender,SizeChangedEventArgs e)=>FitHistoryRow((ToggleButton)sender);

    void InitHistory()
    {
        Switch("KeepHistory").IsChecked=read().keepHistory;
        Combo("HistoryDays").SelectedValue=read().historyDays.ToString();
        if(Combo("HistoryDays").SelectedIndex<0)Combo("HistoryDays").SelectedIndex=0;
        Get<Button>("DataFolder").Click+=(s,e)=>{
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Settings.Folder){UseShellExecute=true});
            }
            catch {Label("Feedback","Не удалось открыть папку данных.");}
        };
        using(var stream=typeof(NativePanel).Assembly.GetManifestResourceStream("history"))
            historyView=(StackPanel)XamlReader.Load(stream);
        Get<StackPanel>("HistoryPage").Children.Add(historyView);
        historyList=(ItemsControl)historyView.FindName("Entries");
        var style=new Style(typeof(ToggleButton));
        style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent,new RoutedEventHandler(HistoryRowLoaded)));
        historyList.Resources.Add(typeof(ToggleButton),style);
        historyMessage=(TextBlock)historyView.FindName("Message");
        moreHistory=(Button)historyView.FindName("More");
        clearHistory=(Button)historyView.FindName("ClearAll");
        moreHistory.Click+=(s,e)=>{historyLimit+=HistoryBatch;QueueHistory();};
        clearHistory.Click+=(s,e)=>{
            if(MessageBox.Show(window,"Удалить все расшифровки и сохранённые копии файлов?",
                "Очистить историю",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                QueueHistory(clear:true);
        };
        historyList.AddHandler(Button.ClickEvent,new RoutedEventHandler(async(s,e)=>{
            var button=e.OriginalSource as Button;
            var row=button?.DataContext as Transcript;
            if(row==null || Exporting)return;
            if(button.Name=="Delete")
            {
                if(!row.HasOriginal || MessageBox.Show(window,"Удалить выбранную расшифровку? Копия файла удалится вместе с последней версией.",
                    "Удалить запись",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                    await QueueHistory(remove:row);
                return;
            }
            if(button.Name=="Export")
            {
                var dialog=new Microsoft.Win32.SaveFileDialog{FileName=Path.GetFileName(row.Source),OverwritePrompt=true};
                if(dialog.ShowDialog(window)!=true)return;
                try
                {
                    Exporting=true;
                    clearHistory.IsEnabled=false;
                    Label("Feedback","Сохранение…");
                    await Task.Run(()=>OriginalStore.Export(Originals,row.Original,dialog.FileName,lifetime.Token));
                    Label("Feedback","Файл сохранён");
                }
                catch {if(!closing)Label("Feedback","Не удалось сохранить файл.");}
                finally {Exporting=false;clearHistory.IsEnabled=true;}
                return;
            }
            if(button.Name!="Copy")return;
            try {Destination.CopyLocal(row.Text);Label("Feedback","Текст скопирован.");}
            catch {Label("Feedback","Не удалось скопировать текст. Повторите попытку.");}
        }));
    }

    public void Remember(string text,DateTime time,string source,Profile profile)
    {
        if(!closing && read().keepHistory && !string.IsNullOrWhiteSpace(text))
            QueueHistory(new Transcript(text,time,source,ModelName(profile)));
    }

    void ShowHistory()
    {
        historyLimit=HistoryBatch;
        ((TextBlock)historyView.FindName("Note")).Text=read().keepHistory
            ?"Расшифровки и копии файлов зашифрованы на этом ПК."
            :"Сохранение новых расшифровок отключено в настройках.";
        QueueHistory();
    }

    static void AttachOriginal(List<Transcript> rows,Transcript entry,string file,string folder,CancellationToken cancel)
    {
        using(var input=File.OpenRead(file))
        using(var sha=SHA256.Create())
        {
            var buffer=new byte[262144];
            int n;
            while((n=input.Read(buffer,0,buffer.Length))>0)
            {
                cancel.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer,0,n,buffer,0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(),0,0);
            entry.Fingerprint=Convert.ToBase64String(sha.Hash);
        }
        var previous=rows.Where(r=>r.Fingerprint==entry.Fingerprint).ToArray();
        entry.Revision=previous.Select(r=>r.Revision).DefaultIfEmpty().Max()+1;
        var existing=previous.FirstOrDefault(r=>r.HasOriginal && OriginalStore.Exists(folder,r.Original));
        entry.Original=existing?.Original??OriginalStore.Archive(folder,file,cancel);
    }

    static Transcript[][] GroupHistory(List<Transcript> rows)=>rows.AsEnumerable().Reverse()
        .GroupBy(r=>r.Fingerprint==""?(object)r:r.Fingerprint).Select(group=>group.ToArray()).ToArray();

    static void DeleteUnused(string folder,IEnumerable<Transcript> deleted,List<Transcript> remaining)
    {
        foreach(var id in deleted.Where(r=>r.HasOriginal).Select(r=>r.Original).Except(remaining.Select(r=>r.Original)))
            OriginalStore.Delete(folder,id);
    }

    Task QueueHistory(Transcript add=null,Transcript remove=null,bool clear=false,string file=null,CancellationToken cancel=default)
    {
        int limit=historyView!=null && Get<StackPanel>("HistoryPage").Visibility==Visibility.Visible ? historyLimit : 0;
        var dispatcher=historyView?.Dispatcher;
        int days=Exporting?0:read().historyDays;
        var now=DateTime.Now;
        bool saved=false;
        bool newArchive=false;
        Action work=()=>{
            try
            {
                string path=hotkey==null?null:Path.Combine(Settings.Folder,"history.dat");
                if(history==null)history=path==null?new List<Transcript>():LoadHistory(path);
                if(file!=null)
                {
                    try
                    {
                        AttachOriginal(history,add,file,Originals,cancel);
                        newArchive=!history.Any(r=>r.Original==add.Original);
                    }
                    catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException){}
                    cancel.ThrowIfCancellationRequested();
                }
                var deleted=history.Where(r=>clear || r==remove || Expired(r.Time,now,days)).ToHashSet();
                if(deleted.Count>0)history.RemoveAll(deleted.Contains);
                if(add!=null)history.Add(add);
                if(clear || add!=null || deleted.Count>0)
                {
                    if(path!=null)
                    {
                        SaveHistory(path,history);
                        saved=true;
                        if(deleted.Count!=0)DeleteUnused(Originals,deleted,history);
                    }
                    historyError="";
                }
            }
            catch(Exception)
            {
                if(!saved && newArchive)
                {
                    try {OriginalStore.Delete(Originals,add.Original);}
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                }
                history=null;
                historyError=clear || remove!=null?"Не удалось удалить запись. Повторите попытку.":
                    add!=null?"Не удалось сохранить расшифровку.":"Не удалось прочитать историю.";
            }
            if(limit==0)
            {
                if(historyError!="" && dispatcher!=null && !closing)
                    dispatcher.BeginInvoke(new Action(()=>Label("Feedback",historyError)));
                return;
            }
            var groups=history==null?Array.Empty<Transcript[]>():GroupHistory(history);
            int count=groups.Length;
            var rows=groups.Take(limit).ToArray();
            string message=historyError;
            Action render=()=>{
                if(closing)return;
                historyList.ItemsSource=rows;
                clearHistory.IsEnabled=!Exporting && count>0;
                moreHistory.Visibility=count>limit?Visibility.Visible:Visibility.Collapsed;
                historyMessage.Text=message!=""?message:count==0?"Здесь пока нет расшифровок.":"";
            };
            if(dispatcher.CheckAccess())render();
            else dispatcher.BeginInvoke(render);
        };
        if(hotkey==null){work();return Task.CompletedTask;}
        // Serialize disk changes and drain them on Dispose without waiting for UI callbacks.
        return historyWork=(historyWork??Task.CompletedTask).ContinueWith(_=>work(),TaskScheduler.Default);
    }
}
