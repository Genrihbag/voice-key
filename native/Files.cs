using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

internal sealed partial class NativePanel
{
    StackPanel files;
    CancellationTokenSource fileJob;
    string mediaPath;
    public bool FileBusy=>fileJob!=null;
    public Func<bool> CanStartFile;
    T FileControl<T>(string name) where T:class => (T)files.FindName(name);
    ComboBox FileModels=>FileControl<ComboBox>("FileModels");
    string SelectedFileModel=>FileModels.SelectedValue as string??read().fileModel;
    void FileStatus(string text)=>FileControl<TextBlock>("Status").Text=text;

    void InitFiles()
    {
        using var stream=typeof(NativePanel).Assembly.GetManifestResourceStream("files");
        files=(StackPanel)XamlReader.Load(stream);
        Get<StackPanel>("FilesPage").Children.Add(files);
        FileControl<Button>("ModelsLink").Click+=(s,e)=>Page("Models");
        FileControl<Button>("Install").Click+=(s,e)=>RunFile(true);
        FileControl<Button>("Start").Click+=(s,e)=>RunFile(false);
        FileControl<Button>("Detach").Click+=(s,e)=>ChooseMedia(null);
        FileControl<Button>("Cancel").Click+=(s,e)=>{
            FileStatus("Отмена…");
            FileControl<Button>("Cancel").IsEnabled=false;
            fileJob?.Cancel();
        };
        FileControl<Button>("Copy").Click+=(s,e)=>{
            try {Destination.CopyLocal(FileControl<TextBox>("Transcript").Text);FileStatus("Текст скопирован");}
            catch(System.Runtime.InteropServices.ExternalException){FileStatus("Буфер обмена занят. Повторите ещё раз.");}
        };
        FileControl<Button>("Pick").Click+=(s,e)=>{
            var dialog=new Microsoft.Win32.OpenFileDialog {Title="Выберите аудио или видео",Filter="Все файлы|*.*"};
            if(dialog.ShowDialog(window)==true)ChooseMedia(dialog.FileName);
        };
        files.PreviewDragOver+=(s,e)=>{
            e.Effects=!FileBusy && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
        };
        files.PreviewDrop+=(s,e)=>{
            e.Handled=true;
            if(FileBusy)return;
            var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
            if(paths?.Length==1)ChooseMedia(paths[0]);
            else FileStatus("Выберите один файл.");
        };
    }

    void ShowFiles()
    {
        if(FileBusy)return;
        FileModels.SelectionChanged-=SaveFileModel;
        FileModels.Items.Clear();
        foreach(var model in Packages.Models.Where(m=>m.Available))
            FileModels.Items.Add(new ComboBoxItem {Tag=model.Id,Content=model.Title+"  ·  "+model});
        int localCount=FileModels.Items.Count;
        var cfg=read();
        foreach(var id in RouterIds(cfg).OrderBy(x=>x))
            FileModels.Items.Add(new ComboBoxItem {Tag=Settings.RouterPrefix+id,Content="OpenRouter · "+id});
        FileModels.SelectedValue=cfg.fileModel;
        if(string.IsNullOrEmpty(cfg.fileModel) && localCount>0)
        {
            FileModels.SelectedValue=cfg.profiles["Локально"].model;
            if(FileModels.SelectedIndex<0)FileModels.SelectedIndex=0;
        }
        FileModels.SelectionChanged+=SaveFileModel;
        FileControls();
    }

    void SaveFileModel(object sender,SelectionChangedEventArgs e)
    {
        if(FileModels.SelectedIndex<0)return;
        try
        {
            var next=Snapshot();
            next.fileModel=SelectedFileModel;
            apply(next);
            FileControls();
        }
        catch(Exception ex){ShowFiles();FileStatus(ex.Message);}
    }

    void FileControls()
    {
        bool installed=Packages.Media.Installed;
        bool cloud=FileModels.SelectedIndex>=0 && SelectedFileModel.StartsWith(Settings.RouterPrefix,StringComparison.Ordinal);
        FileControl<TextBlock>("ModelHint").Text=FileModels.SelectedIndex<0?
            (FileModels.Items.Count==0?"Скачайте модель или подключите OpenRouter.":"Выберите доступную модель."):
            cloud?"Аудио отправляется в OpenRouter. Возможна оплата.":
            read().keepHistory?"В истории останутся текст и зашифрованная копия файла.":"История отключена.";
        FileControl<DockPanel>("Decoder").Visibility=installed?Visibility.Collapsed:Visibility.Visible;
        FileControl<Button>("Install").IsEnabled=FileControl<Button>("Pick").IsEnabled=!FileBusy;
        FileControl<Button>("Detach").Visibility=mediaPath!=null && !FileBusy?Visibility.Visible:Visibility.Collapsed;
        FileModels.IsEnabled=!FileBusy && FileModels.Items.Count>0;
        var start=FileControl<Button>("Start");
        start.Content=cloud?"Отправить в OpenRouter":"Расшифровать";
        start.IsEnabled=installed && mediaPath!=null && FileModels.SelectedIndex>=0;
        start.Visibility=FileBusy?Visibility.Collapsed:Visibility.Visible;
        var cancel=FileControl<Button>("Cancel");
        cancel.IsEnabled=FileBusy;
        cancel.Visibility=FileControl<ProgressBar>("Progress").Visibility=FileBusy?Visibility.Visible:Visibility.Collapsed;
    }

    void ChooseMedia(string path)
    {
        if(FileBusy)return;
        if(path!=null && !LocalMedia(path)){FileStatus("Выберите файл на этом компьютере.");return;}
        mediaPath=path;
        var name=FileControl<TextBlock>("Filename");
        name.ToolTip=Path.GetFileName(path);
        name.Text=Path.GetFileName(path)??"Перетащите аудио или видео";
        if(path!=null)
        {
            FileControl<Border>("Result").Visibility=Visibility.Collapsed;
            FileControl<TextBox>("Transcript").Clear();
        }
        FileStatus("");
        FileControls();
    }

    async void RunFile(bool install)
    {
        if(FileBusy || (!install && mediaPath==null))return;
        if(!install && CanStartFile?.Invoke()==false){FileStatus("Сначала завершите диктовку.");return;}
        using var job=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        fileJob=job;
        FileControls();
        var progress=new Progress<string>(message=>{
            if(fileJob==job && !job.IsCancellationRequested)FileStatus(message);
        });
        try
        {
            if(install)
            {
                FileStatus("Загрузка FFmpeg…");
                await Packages.Media.Install(progress,job.Token);
                job.Token.ThrowIfCancellationRequested();
                FileStatus("FFmpeg установлен");
                return;
            }
            var selection=Snapshot();
            selection.fileModel=SelectedFileModel;
            var profile=selection.FileProfile();
            using var source=File.Open(mediaPath,FileMode.Open,FileAccess.Read,FileShare.Read);
            string text;
            if(profile.url==Providers.OpenRouter)
            {
                if(MessageBox.Show(window,"Отправить аудио из «"+Path.GetFileName(mediaPath)+"» в OpenRouter?\nМодель: "+profile.model+
                    "\nДлинные записи отправляются частями. Возможна оплата.","Расшифровка в облаке",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                {FileStatus("");return;}
                FileStatus("Отправка аудио в OpenRouter…");
                text=await Task.Run(()=>CloudMedia(mediaPath,wav=>Providers.Transcribe(profile,wav,job.Token)
                    .GetAwaiter().GetResult(),job.Token,progress));
            }
            else
            {
                FileStatus("Распознавание…");
                text=await TranscribeMedia(mediaPath,profile,job.Token,progress);
            }
            job.Token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(text)){FileStatus("Речь не обнаружена.");return;}
            FileControl<TextBox>("Transcript").Text=text;
            FileControl<Border>("Result").Visibility=Visibility.Visible;
            string original="";
            if(read().keepHistory)
            {
                FileStatus("Сохранение в историю…");
                try {original=await Task.Run(()=>OriginalStore.Archive(Originals,mediaPath,job.Token));}
                catch(Exception) when(!job.IsCancellationRequested)
                {
                    Remember(text,DateTime.Now,Path.GetFileName(mediaPath));
                    FileStatus("Текст готов. Не удалось сохранить копию файла.");
                    return;
                }
                if(job.IsCancellationRequested || !read().keepHistory || closing)
                {
                    OriginalStore.Delete(Originals,original);
                    return;
                }
                Remember(text,DateTime.Now,Path.GetFileName(mediaPath),original);
            }
            FileStatus("Готово");
        }
        catch(Exception ex)
        {
            if(!closing)FileStatus(job.IsCancellationRequested?"Отменено":ex.Message);
        }
        finally
        {
            fileJob=null;
            if(!closing){Engine.Prepare(read().Active());ShowFiles();}
        }
    }

    internal static Task<string> CheckMedia(string path,Profile profile,CancellationToken cancel)
        =>TranscribeMedia(path,profile,cancel,null);

    internal static string CloudMedia(string path,Func<byte[],string> transcribe,CancellationToken cancel,IProgress<string> progress)
    {
        using var stop=new ManualResetEvent(false);
        using var buffer=new MemoryStream();
        buffer.Position=44;
        var result=new System.Text.StringBuilder();
        int quiet=0;
        void Flush()
        {
            if(buffer.Length<=44)return;
            cancel.ThrowIfCancellationRequested();
            var text=transcribe(Speech.Wav(buffer)).Trim();
            if(text.Length>0)result.Append(result.Length==0?text:Engine.JoinPhrase(result[result.Length-1],text,true));
            buffer.SetLength(0);
            buffer.Position=44;
            quiet=0;
        }
        DecodeMedia(path,block=>{
            buffer.Write(block,0,block.Length);
            if(buffer.Length<60*32000)return;
            bool silence=true;
            for(int i=0;i+1<block.Length;i+=2)
                if(Math.Abs((int)BitConverter.ToInt16(block,i))>400){silence=false;break;}
            quiet=silence?quiet+1:0;
            if(quiet>=15 || buffer.Length>=90*32000)Flush();
        },stop,cancel,progress);
        Flush();
        return Proofreader.FormatFile(result.ToString());
    }

    static Task<string> TranscribeMedia(string path,Profile profile,CancellationToken cancel,IProgress<string> progress)
        =>Task.Run(async ()=>{
            if(profile.url!=Profile.Local)throw new ArgumentException("Ожидалась локальная модель.");
            var local=new Profile {url=Profile.Local,protocol="http",fileInput=true,model=profile.model,acceleration=profile.acceleration,
                budget=profile.budget,dictionary=profile.dictionary,topics=profile.topics};
            if(!Packages.Ready(local))throw new IOException("Проверьте установку модели и ускорения.");
            using var stop=new ManualResetEvent(false);
            string result="";
            await Speech.Run(local,send=>DecodeMedia(path,send,stop,cancel,progress),stop,
                (text,final,review)=>{if(final)result=text;},cancel);
            cancel.ThrowIfCancellationRequested();
            return result;
        },cancel);

    static bool LocalMedia(string path)
    {
        if(string.IsNullOrEmpty(path) || path.Length<4 || path[1]!=':' || (path[2]!='\\' && path[2]!='/') ||
           path.IndexOf('"')>=0 || path.IndexOf(':',2)>=0)return false;
        char drive=char.ToUpperInvariant(path[0]);
        return drive>='A' && drive<='Z' && new DriveInfo(drive.ToString()).DriveType!=DriveType.Network && File.Exists(path);
    }

    static void DecodeMedia(string path,Action<byte[]> send,ManualResetEvent stop,CancellationToken cancel,IProgress<string> progress)
    {
        cancel.ThrowIfCancellationRequested();
        path=Path.GetFullPath(path);
        if(!LocalMedia(path))throw new IOException("Выберите доступный локальный файл.");
        if(!Packages.Media.Installed)throw new IOException("Сначала скачайте FFmpeg.");
        var exe=Path.Combine(Packages.Media.Location,"ffmpeg.exe");
        // Keep seekable input for MP4, but exclude playlists and script demuxers.
        const string formats="mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,asf,flv,mpeg,mpegts,mxf,ogg,wav,w64,mp3,aac,flac,aiff,amr,ape,caf,ac3,eac3,dts,au,wv,tta";
        var args="-nostdin -loglevel quiet -threads 2 -protocol_whitelist file -format_whitelist "+formats+
            " -i \""+path+"\" -map 0:a:0 -ac 1 -ar 16000 -f s16le pipe:1";
        using var decoder=Process.Start(new ProcessStartInfo(exe,args){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
        });
        void Kill()
        {
            try {if(!decoder.HasExited)decoder.Kill();}
            catch(InvalidOperationException){}
            catch(System.ComponentModel.Win32Exception){}
        }
        using var registration=cancel.Register(Kill);
        var stopped=ThreadPool.RegisterWaitForSingleObject(stop,(_,timeout)=>Kill(),null,Timeout.Infinite,true);
        try
        {
            var pcm=decoder.StandardOutput.BaseStream;
            long frames=0;
            var clock=Stopwatch.StartNew();
            while(!stop.WaitOne(0))
            {
                cancel.ThrowIfCancellationRequested();
                var block=new byte[640];
                int length=0,n;
                while(length<block.Length && (n=pcm.Read(block,length,block.Length-length))>0)length+=n;
                if(length==0)break;
                if(length<block.Length)Array.Resize(ref block,length);
                send(block);
                frames++;
                if(progress!=null && clock.ElapsedMilliseconds>=400)
                {
                    progress.Report("Прочитано · "+TimeSpan.FromSeconds(frames/50));
                    clock.Restart();
                }
            }
            cancel.ThrowIfCancellationRequested();
            if(stop.WaitOne(0))return;
            decoder.WaitForExit();
            if(decoder.ExitCode!=0 || frames==0)throw new IOException("Не удалось прочитать звуковую дорожку.");
            progress?.Report("Завершение распознавания…");
        }
        finally {stopped.Unregister(null);Kill();}
    }
}
