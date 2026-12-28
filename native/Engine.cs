using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal static partial class Engine
{
    static readonly object gate=new object();
    static Process process;
    static BinaryReader reader;
    static BinaryWriter writer;
    static string active;
    static int budget;
    static bool gpu;
    static volatile bool closed;
    static bool busyGpu;
    static int idleSeconds=30;
    static readonly Stopwatch idle=new Stopwatch();
    static readonly Timer release=new Timer(_=>{
        lock(gate)ScheduleRelease();
    },null,Timeout.Infinite,Timeout.Infinite);
    public static volatile string Status="Ожидание";
    public static volatile string Device="";
    static Lexicon lexicon;

    static void ScheduleRelease()
    {
        if(!idle.IsRunning || idleSeconds==0)
        {
            release.Change(Timeout.Infinite,Timeout.Infinite);
            return;
        }
        long remaining=idleSeconds*1000L-idle.ElapsedMilliseconds;
        if(remaining<=0)Stop();
        else release.Change(remaining,Timeout.Infinite);
    }

    static void SetIdleTime(Profile p)
    {
        idleSeconds=p.idleSeconds>=0 && p.idleSeconds<=900?p.idleSeconds:30;
        ScheduleRelease();
    }

    public static void Prepare(Profile p)
    {
        Task.Run(()=>{
            lock(gate)
            {
                if(closed)return;
                if(active!=null && (p.url!=Profile.Local || active!=p.model || Packages.UseGpu(p)!=gpu || budget!=p.budget))Stop();
                else SetIdleTime(p);
            }
        });
    }

    static void Stop()
    {
        active=null;
        Device="";
        idle.Reset();
        release.Change(Timeout.Infinite,Timeout.Infinite);
        if(process!=null)
        {
            try
            {
                if(!process.HasExited)process.Kill();
                process.WaitForExit(3000);
            }
            catch(InvalidOperationException){}
            process.Dispose();process=null;
        }
        Status="Ожидание";
    }
    public static void Close(){closed=true;lock(gate)Stop();}
    static string Read()
    {
        int n=reader.ReadInt32();
        if(n<0 || n>65536)throw new IOException("Неверный ответ движка.");
        var bytes=reader.ReadBytes(n);
        if(bytes.Length!=n)throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes);
    }
    static void Launch(Profile p,Packages backend)
    {
        bool tiny=Packages.Model(p).Tiny;
        string file=tiny?"TinyEngine.exe":backend==Packages.Ort?"GigaEngine.exe":"VoiceEngine.exe";
        var source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,file);
        string exe=tiny?source:Path.Combine(backend.Location,file);
        if(!tiny && (!File.Exists(exe) || File.GetLastWriteTimeUtc(exe)!=File.GetLastWriteTimeUtc(source) ||
           new FileInfo(exe).Length!=new FileInfo(source).Length))
            File.Copy(source,exe,true);
        string deviceName=backend==Packages.Cuda?"cuda":"cpu";
        var info=new ProcessStartInfo(exe,"../"+Path.GetFileName(Packages.Model(p).Location)+" "+deviceName){
            WorkingDirectory=tiny?AppDomain.CurrentDomain.BaseDirectory:backend.Location,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        info.EnvironmentVariables["VOICEKEY_BUDGET"]=p.budget.ToString();
        process=Process.Start(info);
        process.BeginErrorReadLine();
        writer=new BinaryWriter(process.StandardInput.BaseStream);
        reader=new BinaryReader(process.StandardOutput.BaseStream);
        try
        {
            if(tiny)
            {
                SendWeights(Packages.Model(p),128<<20);
                SendWeights(Packages.Vad,8<<20);
            }
            if(Read()!=deviceName)throw new IOException("Движок не подтвердил запуск.");
        }
        catch(EndOfStreamException)
        {
            int code=process.WaitForExit(1000)?process.ExitCode:-1;
            throw new IOException(code==3?"CUDA не видит видеокарту. Выберите CPU или обновите драйвер.":
                code==4?"Не удалось открыть модель. Проверьте лимит памяти и файлы модели.":
                code==7?"Windows не разрешила задать лимиты. Запустите VoiceKey вне песочницы.":
                $"Движок {deviceName} прервал запуск (код {code}).");
        }
        gpu=backend==Packages.Cuda;
    }
    static void SendWeights(Packages model,int limit)
    {
        using var input=File.OpenRead(model.Location);
        using var gzip=new System.IO.Compression.GZipStream(input,System.IO.Compression.CompressionMode.Decompress);
        using var data=new MemoryStream();
        var buffer=new byte[65536];
        int n;
        while((n=gzip.Read(buffer,0,buffer.Length))>0)
        {
            if(data.Length+n>limit)throw new InvalidDataException("Слишком большой файл TinyASR.");
            data.Write(buffer,0,n);
        }
        writer.Write((int)data.Length);
        writer.Write(data.GetBuffer(),0,(int)data.Length);
        writer.Flush();
    }
    static long Start(Profile p,bool benchmark=false)
    {
        if(closed)throw new OperationCanceledException();
        var model=Packages.Model(p);
        bool requested=Packages.UseGpu(p);
        bool reuse=active==p.model && process!=null && !process.HasExited;
        var stats=requested?Packages.ReadGpu(benchmark):default;
        var free=stats.free;
        bool enough=!requested || free>=(reuse && gpu?1024:model.GpuBudget);
        if(!enough && p.acceleration=="cuda")
        {
            Stop();
            throw new IOException(free==0?"Не удалось проверить VRAM. Выберите «Автоматически».":$"Свободно {free} МБ VRAM. Выберите CPU или освободите видеопамять.");
        }
        bool useGpu=requested && enough;
        busyGpu=useGpu && stats.load>=75;
        if(reuse && gpu==useGpu && budget==p.budget)return free;
        Stop();
        Status="Загрузка "+model.Title+"…";
        try
        {
            try {Launch(p,model==Packages.Giga?Packages.Ort:useGpu?Packages.Cuda:Packages.Cpu);}
            catch when (p.acceleration=="auto" && useGpu){Stop();Launch(p,Packages.Cpu);}
            active=p.model;
            budget=p.budget;
            Device=gpu?"GPU":requested?"CPU · резерв":"CPU";
            Status=model.Title+" · "+Device;
            return free;
        }
        catch(Exception e)
        {
            Stop();
            Status=e is IOException?e.Message:"Не удалось запустить "+model.Title+": "+e.Message;
            throw new IOException(Status,e);
        }
    }
    static string Decode(byte[] data,int length,string draft,bool file=false)
    {
        var prompt=Encoding.UTF8.GetBytes(active.StartsWith("tinyasr-")?lexicon.TinyPrompt():lexicon.Prompt(draft));
        string Pass(bool full)
        {
            writer.Write(length/2 | (full?int.MinValue:0));writer.Write(data,0,length);
            writer.Write(prompt.Length);writer.Write(prompt);writer.Flush();
            return Clean(Read().Trim());
        }
        if(active.StartsWith("tinyasr-"))return Pass(false);
        if(file && !gpu && active!=Packages.Giga.Id && !active.StartsWith("parakeet"))return Pass(true);
        var first=Pass(false);
        if(gpu || active==Packages.Giga.Id || active.StartsWith("parakeet") || !HasLoop(first))return first;
        return Choose(first,Pass(true));
    }
    static string[] Words(string text)=>Regex.Matches(text.ToLowerInvariant().Replace('ё','е'),@"[\p{L}\d]+")
        .Cast<Match>().Select(m=>m.Value).ToArray();
    internal static bool HasLoop(string text)
    {
        var w=Words(text);
        for(int i=0;i<w.Length;i++)
            for(int n=1;n<=Math.Min(40,(w.Length-i)/2);n++)
            {
                if(w[i]!=w[i+n])continue;
                int j=1;
                while(j<n && w[i+j]==w[i+j+n])j++;
                if(j==n)return true;
            }
        return false;
    }
    internal static string Choose(string first,string full)
    {
        // Keep intentional repetitions if confirmed; never drop unrelated words on a retry.
        var a=Words(first);
        var b=Words(full);
        if(b.Length==0 || b.Length>=a.Length || a.Except(b).Any())return first;
        int j=0;
        foreach(var word in a)if(j<b.Length && word==b[j])j++;
        return j==b.Length?full:first;
    }
    internal static string AfterPhrase(string before,string combined)
    {
        var a=Words(before);
        var b=Words(combined);
        if(a.Length==0 || b.Length<=a.Length || !a.SequenceEqual(b.Take(a.Length)))return null;
        var matches=Regex.Matches(combined,@"[\p{L}\d]+");
        int pos=matches[a.Length].Index;
        var prior=matches[a.Length-1];
        int end=prior.Index+prior.Length;
        // A joint pass can recover a missing mark, but cannot replace one already inserted.
        if(char.IsLetterOrDigit(before[before.Length-1]) && end<pos &&
           Regex.IsMatch(combined.Substring(end,pos-end),@"^[.,!?…;:]+\s*$"))
            return combined.Substring(end,pos-end).Trim()+" "+combined.Substring(pos);
        return combined.Substring(pos);
    }

    internal static string JoinPhrase(char last,string next,bool pause)
    {
        if(next.Length==0)return "";
        if(".,!?…;:".IndexOf(next[0])>=0)return next;
        if(".!?…".IndexOf(last)>=0)
            return " "+(Regex.IsMatch(next,@"^[а-яё]+\b")?char.ToUpperInvariant(next[0])+next.Substring(1):next);
        bool bare=char.IsLetterOrDigit(last);
        if(Regex.IsMatch(next,@"^(А|Но|Поэтому|Зато|Однако|Чтобы|Потому что|Хотя|Если|Когда|И|Или)\b"))
        {
            string mark=bare && !Regex.IsMatch(next,@"^(И|Или)\b")?",":"";
            return mark+" "+char.ToLowerInvariant(next[0])+next.Substring(1);
        }
        if(pause && bare && Regex.IsMatch(next,@"^[А-ЯЁ][а-яё]+\s+[а-яё]"))
            return ". "+next;
        return " "+next;
    }

    internal static int QuietCut(byte[] pcm,int size)
    {
        int best=size,lowest=int.MaxValue;
        for(int i=size-64000;i<=size-3200;i+=640)
        {
            int energy=0;
            for(int j=i;j<i+3200;j+=2)energy+=Math.Abs((int)BitConverter.ToInt16(pcm,j));
            if(energy<=lowest){best=i+1600;lowest=energy;}
        }
        return best;
    }
    internal static string Clean(string text)
    {
        text=Regex.Replace(text,@"(?<!\w)субтитры\s+(?:с?делал|создал|создавал)\s*[:—-]?\s*(?:dima\s*torzok|дима\s*т[ао]р(?:а?з|ж)ок)\b[.!…]*","",RegexOptions.IgnoreCase);
        text=Regex.Replace(text,@"\s+"," ").Trim();
        text=Regex.Replace(text,@"(?:^|(?<=[.!?…])\s+)(продолжение следует|спасибо за просмотр|подписывайтесь на (наш |мой )?канал)(\.{3}|…)$","",RegexOptions.IgnoreCase);
        text=Regex.Replace(text,@"(?<=[а-яёА-ЯЁ]{2})\.(?=[А-ЯЁ][а-яё])",". ");
        return lexicon?.Replace(text)??text;
    }

    // Live sends only the prefix confirmed by two passes. The uncommitted end can change.
    internal static string Stable(string a,string b)
    {
        int i=0,end=0;
        while(i<a.Length && i<b.Length && a[i]==b[i])
        {
            if(a[i]==' ')end=i;
            i++;
        }
        var partial=Regex.Match(b,@"(?<!\w)субтитры(?:\s+\S+){0,3}$",RegexOptions.IgnoreCase);
        if(partial.Success)end=Math.Min(end,partial.Index);
        return b.Substring(0,end).TrimEnd().TrimEnd('.',',','!','?',':',';','…');
    }
    internal static string TinyPrefix(string previous,string current,bool starting)
    {
        // The last word of a longer preview is often revised when the next audio arrives.
        if(starting && current.IndexOf(' ')<0)
            return Stable(previous.TrimEnd('.',',','!','?',':',';','…')+" ",current.TrimEnd('.',',','!','?',':',';','…')+" ");
        return Stable(previous+" ",current);
    }
    internal static string Remaining(string sent,string current)
    {
        if(current.StartsWith(sent,StringComparison.Ordinal))return current.Substring(sent.Length);
        if(current.Length==0)return "";
        var words=current.Split(' ');
        var prior=sent.Split(' ');
        for(int count=Math.Min(4,prior.Length);count>=2;count--)
        {
            var anchor=string.Join(" ",prior.Skip(prior.Length-count));
            int pos=current.IndexOf(anchor,StringComparison.OrdinalIgnoreCase);
            if(pos>=0 && pos==current.LastIndexOf(anchor,StringComparison.OrdinalIgnoreCase))
                return current.Substring(pos+anchor.Length);
        }
        return words.Length>prior.Length?" "+string.Join(" ",words.Skip(prior.Length)):"";
    }
    internal static string LiveDelta(string sent,string prefix)
    {
        if(prefix.StartsWith(sent,StringComparison.Ordinal))return prefix.Substring(sent.Length);
        // A revised comma or casing earlier in the phrase must not stall subsequent words.
        var prior=Words(sent);
        var current=Regex.Matches(prefix,@"[\p{L}\d]+");
        if(prior.Length==0 || current.Count==0)return "";
        var words=Words(prefix);
        int end=prior.Length;
        if(!prior.SequenceEqual(words.Take(end)))
        {
            if(end<2)return "";
            int match=0;
            for(int i=1;i<words.Length;i++)
                if(words[i-1]==prior[end-2] && words[i]==prior[end-1])
                {
                    if(match!=0)return "";
                    match=i+1;
                }
            if(match==0 || match==words.Length)return "";
            end=match;
        }
        if(end>=current.Count)return "";
        var last=current[end-1];
        return prefix.Substring(last.Index+last.Length);
    }
    internal static int PreviewDelay(int interval,bool busy,long decodeMs)
    {
        if(busy)return 2000;
        // Leave time for capture and insertion when a preview is slower than requested.
        return (int)Math.Max(interval,Math.Min(2000,decodeMs*3));
    }

    internal static string Confirmed(Queue<string> history,string current,int count,bool tiny,bool starting)
    {
        string prefix=current;
        foreach(string prior in history)
        {
            string match=tiny?TinyPrefix(prior,current,starting):Stable(prior,current);
            if(match.Length<prefix.Length)prefix=match;
        }
        history.Enqueue(current);
        if(history.Count<count)return "";
        history.Dequeue();
        return prefix;
    }

    static void TinyLive(Profile p,BlockingCollection<byte[]> queue,Action<string,bool,string> publish,CancellationToken cancel)
    {
        var prompt=Encoding.UTF8.GetBytes(lexicon.TinyPrompt());
        var transcript=new StringBuilder();
        var history=new Queue<string>();
        string sent="";
        bool first=true;
        void Push(byte[] buffer)
        {
            int size=buffer.Length;
            cancel.ThrowIfCancellationRequested();
            writer.Write((first?int.MinValue:0) | 0x40000000 | size/2);
            writer.Write(buffer,0,size);
            writer.Write(first?prompt.Length:0);
            if(first)writer.Write(prompt);
            first=false;
            writer.Flush();
            string committed=Clean(Read()),partial=Clean(Read());
            cancel.ThrowIfCancellationRequested();
            void Emit(string text)
            {
                if(text.Length==0)return;
                if(sent.Length==0 && transcript.Length>0)text=" "+text;
                transcript.Append(text);
                publish(text,false,null);
            }
            if(committed.Length>0)
            {
                Emit(Remaining(sent,committed));
                // A preview can already include the beginning of the next sentence.
                sent=Remaining(committed,sent).TrimStart();
                history.Clear();
            }
            string prefix=lexicon.CompleteWords(Confirmed(history,partial,p.Confirmations,true,transcript.Length==0));
            string delta=LiveDelta(sent,prefix);
            if(delta.Length>0)
            {
                Emit(delta);
                sent=prefix;
            }
        }
        foreach(var block in Speech.LiveBlocks(queue.GetConsumingEnumerable(cancel),p.LiveInterval))Push(block);
        Push(Array.Empty<byte>());
        publish(transcript.ToString(),true,null);
    }
    static void Consume(Profile p,BlockingCollection<byte[]> queue,Action<string,bool,string> publish,CancellationToken cancel)
    {
        lexicon=new Lexicon(p.dictionary,p.topics,Packages.Model(p).Tiny);
        int interval=p.LiveInterval;
        bool live=!p.fileInput && p.protocol=="ws";
        if(live && Packages.Model(p).Tiny)
        {
            TinyLive(p,queue,publish,cancel);
            return;
        }
        bool fast=gpu || Packages.Model(p).CpuOnly || p.model.StartsWith("parakeet");
        int maxBytes=32000*(p.fileInput?28:12);
        var pcm=new byte[maxBytes+640];
        int length=0,quiet=0,voiced=0,next=32*interval;
        var transcript=new StringBuilder();
        string sent="",previous="",lastPhrase="";
        var history=new Queue<string>();
        byte[] context=null;
        bool paused=false;
        void Emit(string suffix)
        {
            if(suffix.Length==0)return;
            if(sent.Length==0 && transcript.Length>0)
                suffix=JoinPhrase(transcript[transcript.Length-1],suffix,paused);
            transcript.Append(suffix);
            if(live)publish(suffix,false,null);
        }
        void Finish(bool split=false)
        {
            int cut=split?QuietCut(pcm,length):length;
            if(voiced>=4)
            {
                var draft=previous==""?lastPhrase:previous;
                string text=null;
                if(context!=null && context.Length+cut<=16*32000)
                {
                    var joined=new byte[context.Length+cut];
                    Buffer.BlockCopy(context,0,joined,0,context.Length);
                    Buffer.BlockCopy(pcm,0,joined,context.Length,cut);
                    text=AfterPhrase(lastPhrase,Decode(joined,joined.Length,draft));
                    if(sent.Length>0 && text!=null)text=text.TrimStart(' ','.',',','!','?','…',';',':');
                }
                if(text==null)text=Decode(pcm,cut,draft,p.fileInput);
                else paused=false;
                lastPhrase=text;
                context=!p.fileInput && fast && text!=""?new byte[cut]:null;
                if(context!=null)Buffer.BlockCopy(pcm,0,context,0,cut);
                cancel.ThrowIfCancellationRequested();
                Emit(Remaining(sent,text));
                if(text.Length>0)paused=!split;
            }
            else context=null;
            length-=cut;
            quiet=voiced=0;
            if(length>0)
            {
                Buffer.BlockCopy(pcm,cut,pcm,0,length);
                for(int pos=0;pos<length;pos+=640)Measure(pcm,pos,Math.Min(640,length-pos));
            }
            next=32*interval;sent=previous="";
            history.Clear();
        }
        void Measure(byte[] data,int offset,int n)
        {
            long energy=0;
            for(int i=offset;i<offset+n-1;i+=2){int sample=BitConverter.ToInt16(data,i);energy+=sample*sample;}
            if(energy>150L*150*n/2){voiced++;quiet=0;}else quiet++;
        }
        foreach(var data in queue.GetConsumingEnumerable(cancel))
        {
            for(int offset=0;offset<data.Length;offset+=640)
            {
                int n=Math.Min(640,data.Length-offset);
                if(length+n>pcm.Length)Finish();
                Buffer.BlockCopy(data,offset,pcm,length,n);length+=n;
                Measure(data,offset,n);
                // Files can wait through short pauses so the model hears both sides of a sentence.
                int pauseFrames=p.fileInput && length<18*32000?80:20;
                if(quiet>=pauseFrames && length>=64000){Finish();continue;}
                if(length>=maxBytes){Finish(true);continue;}
                if(!live || length<next || length>32000*10 || quiet>=8 || voiced<5 || queue.Count>0 || queue.IsAddingCompleted)continue;
                var elapsed=Stopwatch.StartNew();
                var current=Decode(pcm,length,previous==""?lastPhrase:previous);
                next=length+32*PreviewDelay(interval,gpu && busyGpu,elapsed.ElapsedMilliseconds);
                cancel.ThrowIfCancellationRequested();
                string prefix=lexicon.CompleteWords(Confirmed(history,current,p.Confirmations,false,false));
                string delta=LiveDelta(sent,prefix);
                if(delta.Length>0)
                {
                    Emit(delta);
                    sent=prefix;
                }
                previous=current;
            }
        }
        Finish();
        var result=transcript.ToString();
        publish(p.fileInput?Proofreader.FormatFile(result):result,true,null);
    }
    public static async Task Run(Profile p,Action<Action<byte[]>> record,ManualResetEvent stop,
        Action<string,bool,string> publish,CancellationToken cancel,Task turn)
    {
        using var queue=new BlockingCollection<byte[]>(p.fileInput?200:2400);
        using var producer=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var capture=Task.Run(()=>{
            try
            {
                record(bytes=>{
                    if(p.fileInput)queue.Add(bytes,producer.Token);
                    else if(!queue.TryAdd(bytes))throw new IOException("Очередь аудио заполнена.");
                });
            }
            catch(OperationCanceledException) when(producer.IsCancellationRequested){}
            finally {queue.CompleteAdding();}
        });
        try
        {
            await turn.ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            lock(gate)
            {
                idle.Reset();
                try
                {
                    Start(p);
                    Consume(p,queue,publish,cancel);
                }
                finally
                {
                    idle.Restart();
                    SetIdleTime(p);
                }
            }
        }
        catch(EndOfStreamException)
        {
            lock(gate)Stop();
            throw new IOException("Движок остановился. Проверьте доступную память.");
        }
        finally {stop.Set();producer.Cancel();await capture.ConfigureAwait(false);}
    }
}
