using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
        public string Original {get;}
        public bool HasOriginal=>Original!="";
        public string Caption=>Time.ToString("dd.MM.yyyy   HH:mm:ss")+"   ·   "+Source;
        public string Preview=>Text.Substring(0,Math.Min(160,Text.Length)).Replace('\r',' ').Replace('\n',' ')+(Text.Length>160?"…":"");
        public Transcript(string text,DateTime time,string source,string original="")
        {Text=text;Time=time;Source=source??"";Original=original;}
    }

    static List<Transcript> LoadHistory(string path)
    {
        var rows=new List<Transcript>();
        byte[] encrypted;
        try {encrypted=File.ReadAllBytes(path);}
        catch(FileNotFoundException){return rows;}
        catch(DirectoryNotFoundException){return rows;}
        using(var stream=new MemoryStream(ProtectedData.Unprotect(encrypted,null,DataProtectionScope.CurrentUser)))
        using(var reader=new BinaryReader(stream))
            while(stream.Position<stream.Length)
                rows.Add(new Transcript(reader.ReadString(),DateTime.FromBinary(reader.ReadInt64()),reader.ReadString(),reader.ReadString()));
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
                foreach(var row in rows)
                {
                    writer.Write(row.Text);
                    writer.Write(row.Time.ToBinary());
                    writer.Write(row.Source);
                    writer.Write(row.Original);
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
        var sample=new Transcript("Проверка\nVoiceKey",new DateTime(2026,1,2,3,4,5),"файл.ogg",Guid.NewGuid().ToString("N"));
        try
        {
            var rows=new List<Transcript>{sample};
            SaveHistory(path,rows);
            rows.Add(sample);
            SaveHistory(path,rows);
            var loaded=LoadHistory(path);
            if(loaded.Count!=2 || loaded.Any(r=>r.Text!=sample.Text || r.Time!=sample.Time || r.Source!=sample.Source || r.Original!=sample.Original) ||
               System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(sample.Text))
                throw new Exception("History round trip failed");
            loaded.Clear();
            SaveHistory(path,loaded);
            if(File.Exists(path) || LoadHistory(path).Count!=0)throw new Exception("History clear failed");
        }
        finally {File.Delete(path);}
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
                if(!row.HasOriginal || MessageBox.Show(window,"Удалить расшифровку и копию файла из истории?",
                    "Удалить запись",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                    QueueHistory(remove:row);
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

    public void Remember(string text,DateTime time,string source,string original="")
    {
        if(!closing && read().keepHistory && !string.IsNullOrWhiteSpace(text))
            QueueHistory(new Transcript(text,time,source,original));
    }

    void ShowHistory()
    {
        historyLimit=HistoryBatch;
        ((TextBlock)historyView.FindName("Note")).Text=read().keepHistory
            ?"Расшифровки и копии файлов зашифрованы на этом ПК."
            :"Сохранение новых расшифровок отключено в настройках.";
        QueueHistory();
    }

    void QueueHistory(Transcript add=null,Transcript remove=null,bool clear=false)
    {
        int limit=historyView!=null && Get<StackPanel>("HistoryPage").Visibility==Visibility.Visible ? historyLimit : 0;
        var dispatcher=historyView?.Dispatcher;
        int days=Exporting?0:read().historyDays;
        var now=DateTime.Now;
        bool saved=false;
        Action work=()=>{
            try
            {
                string path=hotkey==null?null:Path.Combine(Settings.Folder,"history.dat");
                if(history==null)history=path==null?new List<Transcript>():LoadHistory(path);
                var deleted=history.Where(r=>clear || r==remove || Expired(r.Time,now,days)).ToHashSet();
                if(deleted.Count>0)history.RemoveAll(deleted.Contains);
                if(add!=null)history.Add(add);
                if(clear || add!=null || deleted.Count>0)
                {
                    if(path!=null)
                    {
                        SaveHistory(path,history);
                        saved=true;
                        foreach(var entry in deleted)
                            if(entry.HasOriginal)OriginalStore.Delete(Originals,entry.Original);
                    }
                    historyError="";
                }
            }
            catch(Exception)
            {
                if(!saved && add?.HasOriginal==true)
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
            int count=history?.Count??0;
            var rows=history?.GetRange(Math.Max(0,count-limit),Math.Min(limit,count));
            rows?.Reverse();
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
        if(hotkey==null){work();return;}
        // Serialize disk changes and drain them on Dispose without waiting for UI callbacks.
        if(historyWork==null)
        {
            historyWork=Task.CompletedTask;
            lifetime.Token.Register(()=>historyWork.Wait());
        }
        historyWork=historyWork.ContinueWith(_=>work(),TaskScheduler.Default);
    }
}
