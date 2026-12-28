using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal static partial class Engine
{
    public static Dictionary<string,string> Benchmark(Profile selected,IProgress<string> progress,CancellationToken cancel)
    {
        if(selected.url!=Profile.Local || !Packages.Ready(selected))
            throw new InvalidOperationException("Для теста выберите установленную локальную модель.");
        var p=new Profile {model=selected.model,acceleration=selected.acceleration,budget=selected.budget,
            idleSeconds=selected.idleSeconds,liveIntervalMs=selected.liveIntervalMs,protocol="ws"};
        using var sample=typeof(Engine).Assembly.GetManifestResourceStream("benchmark.wav");
        using var input=new BinaryReader(sample);
        sample.Position=44;
        var pcm=input.ReadBytes((int)sample.Length-44);
        double duration=pcm.Length/32000.0;
        lock(gate)
        {
            cancel.ThrowIfCancellationRequested();
            if(closed)throw new OperationCanceledException();
            Stop();
            try
            {
                progress.Report("Загрузка модели…");
                var clock=Stopwatch.StartNew();
                long free=Start(p,true);
                var loaded=clock.Elapsed.TotalSeconds;
                cancel.ThrowIfCancellationRequested();
                progress.Report("Диктовка в реальном времени…");
                using var queue=new BlockingCollection<byte[]>();
                using var feed=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                // Audio starts at the same time as the cold launch, as with the microphone.
                var playback=Task.Run(()=>{
                    try
                    {
                        for(int i=0;i<pcm.Length;i+=3200)
                        {
                            int count=Math.Min(3200,pcm.Length-i);
                            var block=new byte[count];
                            Buffer.BlockCopy(pcm,i,block,0,count);
                            int wait=(int)Math.Max(0,(i+count)/32-clock.ElapsedMilliseconds);
                            if(feed.Token.WaitHandle.WaitOne(wait))return;
                            queue.Add(block);
                        }
                    }
                    finally {queue.CompleteAdding();}
                });
                double first=0,finished=0;
                bool partial=false;
                try
                {
                    Consume(p,queue,(text,final,_)=>{
                        if(string.IsNullOrWhiteSpace(text))return;
                        if(first==0){first=clock.Elapsed.TotalSeconds;partial=!final;}
                        if(final)finished=clock.Elapsed.TotalSeconds;
                    },cancel);
                }
                finally {feed.Cancel();playback.GetAwaiter().GetResult();}
                cancel.ThrowIfCancellationRequested();
                if(finished==0)throw new IOException("Модель не распознала тестовую запись.");
                progress.Report("Измерение скорости на загруженной модели…");
                var warm=Stopwatch.StartNew();
                var text=Decode(pcm,pcm.Length,"",true);
                warm.Stop();
                cancel.ThrowIfCancellationRequested();
                if(string.IsNullOrWhiteSpace(text))throw new IOException("Не получен результат повторного прохода.");
                process.Refresh();
                double cpu=100*process.TotalProcessorTime.TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount;
                var model=Packages.Model(p);
                var rows=new Dictionary<string,string>{
                    ["Модель"]=model.Title+" · "+model.Precision,
                    ["Движок"]=Device+" · CPU до "+(p.budget+1)*25+"%",
                    ["Холодный запуск"]=$"{loaded:0.00} с",
                    ["Первый текст"]=$"{first:0.00} с"+(partial?"":" · в конце"),
                    ["После остановки"]=$"{Math.Max(0,finished-duration):0.00} с",
                    ["Повторный проход"]=$"{warm.Elapsed.TotalSeconds:0.00} с · {duration/warm.Elapsed.TotalSeconds:0.0}×",
                    ["CPU движка · среднее"]=$"{cpu:0.0}%",
                    ["ОЗУ движка · пик"]=$"{process.PeakWorkingSet64/1048576.0:0} МБ"
                };
                if(gpu)
                {
                    var after=Packages.ReadGpu(true);
                    rows["Изменение VRAM системы"]=after.total>0?$"{free-after.free:+0;-0;0} МБ":"—";
                }
                return rows;
            }
            catch {Stop();throw;}
            finally
            {
                if(active!=null){idle.Restart();SetIdleTime(p);}
            }
        }
    }
}

internal sealed partial class NativePanel
{
    CancellationTokenSource benchmark;
    public bool BenchmarkBusy=>benchmark!=null;

    void InitBenchmark()
    {
        Dash<Button>("Benchmark").Click+=(s,e)=>RunBenchmark();
        Dash<Button>("CopyBenchmark").Click+=(s,e)=>{
            var rows=(Dictionary<string,string>)Dash<ItemsControl>("Measurements").ItemsSource;
            try
            {
                Destination.CopyLocal("VoiceKey "+currentVersion+" · Live · 9,55 с\n"+
                    string.Join("\n",rows.Select(pair=>pair.Key+": "+pair.Value)));
                Label("Feedback","Результат скопирован");
            }
            catch {Label("Feedback","Буфер обмена занят.");}
        };
    }

    async void RunBenchmark()
    {
        if(BenchmarkBusy)
        {
            benchmark.Cancel();
            Dash<TextBlock>("BenchStatus").Text="Остановка после текущего фрагмента…";
            return;
        }
        var statusText=Dash<TextBlock>("BenchStatus");
        var card=Dash<Border>("BenchCard");
        card.Visibility=Visibility.Visible;
        card.BringIntoView();
        if(FileBusy || CanStartFile?.Invoke()==false)
        {
            statusText.Text="Завершите диктовку или обработку файла.";
            return;
        }
        var p=read().Active();
        using var job=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        benchmark=job;
        var button=Dash<Button>("Benchmark");
        var copy=Dash<Button>("CopyBenchmark");
        var result=Dash<ItemsControl>("Measurements");
        result.ItemsSource=null;
        copy.Visibility=Visibility.Collapsed;
        button.Content="Отменить тест";
        var progress=new Progress<string>(message=>{
            if(benchmark==job && !job.IsCancellationRequested)statusText.Text=message;
        });
        try
        {
            var rows=await Task.Run(()=>Engine.Benchmark(p,progress,job.Token));
            job.Token.ThrowIfCancellationRequested();
            result.ItemsSource=rows;
            copy.Visibility=Visibility.Visible;
            statusText.Text="Live · 9,55 с аудио. Скорость измерена без ожидания речи.";
            result.BringIntoView();
        }
        catch(Exception ex)
        {
            if(!closing)statusText.Text=job.IsCancellationRequested?"Тест отменён":ex.Message;
        }
        finally
        {
            benchmark=null;
            button.Content="Тест скорости";
            if(!closing)Engine.Prepare(read().Active());
        }
    }
}
