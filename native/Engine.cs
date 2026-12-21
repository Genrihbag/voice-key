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

internal static class Engine
{
    static readonly object gate=new object();
    static Process process;
    static BinaryReader reader;
    static BinaryWriter writer;
    static string active;
    static bool gpu,closed;
    public static volatile string Status="Модель не загружена";
    static Lexicon lexicon;

    public static void Prepare(Profile p)
    {
        Task.Run(()=>{
            lock(gate)
            {
                if(closed)return;
                if(p.url!=Profile.Local || !Packages.Ready(p)){Stop();return;}
                try {Start(p);}
                catch(Exception e){Status=e.Message;}
            }
        });
    }

    static void Stop()
    {
        active=null;
        if(process!=null)
        {
            try {if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}
            process.Dispose();process=null;
        }
        Status="Модель не загружена";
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
        string exe=Path.Combine(backend.Location,"VoiceEngine.exe");
        var source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"VoiceEngine.exe");
        File.Copy(source,exe,true);
        var info=new ProcessStartInfo(exe,"../"+Path.GetFileName(Packages.Model(p).Location)+" "+backend.Id){
            WorkingDirectory=backend.Location,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        process=Process.Start(info);
        process.BeginErrorReadLine();
        writer=new BinaryWriter(process.StandardInput.BaseStream);
        reader=new BinaryReader(process.StandardOutput.BaseStream);
        if(Read()!=backend.Id)throw new IOException("Не удалось загрузить модель.");
        gpu=backend==Packages.Cuda;
    }
    static void Start(Profile p)
    {
        if(closed)throw new OperationCanceledException();
        string id=p.model+":"+p.acceleration+":"+Packages.UseGpu(p);
        if(active==id && process!=null && !process.HasExited)return;
        Stop();
        Status="Загрузка "+Packages.Model(p).Title+"…";
        try
        {
            try {Launch(p,Packages.UseGpu(p)?Packages.Cuda:Packages.Cpu);}
            catch when (p.acceleration=="auto" && Packages.UseGpu(p)){Stop();Launch(p,Packages.Cpu);}
            active=id;
            Status=Packages.Model(p).Title+" · "+(gpu?"NVIDIA CUDA":"CPU");
        }
        catch(Exception e)
        {
            Stop();
            throw new IOException("Ошибка движка. Проверьте драйвер, Visual C++ x64 и модель.",e);
        }
    }
    static string Decode(byte[] data,int length,string draft)
    {
        var prompt=Encoding.UTF8.GetBytes(lexicon.Prompt(draft));
        writer.Write(length/2);writer.Write(data,0,length);
        writer.Write(prompt.Length);writer.Write(prompt);writer.Flush();
        return Clean(Read().Trim());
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
    static void Consume(Profile p,BlockingCollection<byte[]> queue,Action<string,bool,string> publish,CancellationToken cancel)
    {
        Start(p);
        lexicon=new Lexicon(p.dictionary,p.topics);
        bool live=p.protocol=="ws";
        var pcm=new byte[32000*20];
        int length=0,quiet=0,voiced=0,next=32000;
        string transcript="",sent="",previous="",lastPhrase="";
        void Emit(string suffix)
        {
            if(suffix.Length==0)return;
            if(sent.Length==0 && transcript.Length>0)suffix=" "+suffix;
            transcript+=suffix;
            if(live)publish(suffix,false,null);
        }
        void Finish()
        {
            if(voiced>=4)
            {
                var text=Decode(pcm,length,previous==""?lastPhrase:previous);
                lastPhrase=text;
                cancel.ThrowIfCancellationRequested();
                Emit(Remaining(sent,text));
            }
            length=quiet=voiced=0;next=32000;sent=previous="";
        }
        foreach(var data in queue.GetConsumingEnumerable(cancel))
        {
            for(int offset=0;offset<data.Length;offset+=640)
            {
                int n=Math.Min(640,data.Length-offset);
                if(length+n>pcm.Length)Finish();
                Buffer.BlockCopy(data,offset,pcm,length,n);length+=n;
                long energy=0;
                for(int i=offset;i<offset+n-1;i+=2){int sample=BitConverter.ToInt16(data,i);energy+=sample*sample;}
                if(energy>150L*150*n/2){voiced++;quiet=0;}else quiet++;
                // In both modes decode finished phrases while the microphone keeps recording.
                if((quiet>=20 && length>=64000) || (length>=32000*7 && quiet>=6) || length>=32000*12){Finish();continue;}
                if(!live || !gpu || length<next || quiet>=8 || voiced<5 || queue.Count>0 || queue.IsAddingCompleted)continue;
                next=length+25600;
                var current=Decode(pcm,length,previous==""?lastPhrase:previous);
                cancel.ThrowIfCancellationRequested();
                string prefix=Stable(previous,current);
                if(prefix.Length>sent.Length && prefix.StartsWith(sent,StringComparison.Ordinal))
                {
                    Emit(prefix.Substring(sent.Length));
                    sent=prefix;
                }
                previous=current;
            }
        }
        Finish();
        publish(transcript,true,null);
    }
    public static async Task Run(Profile p,Action<Action<byte[]>> record,ManualResetEvent stop,
        Action<string,bool,string> publish,CancellationToken cancel,Task turn)
    {
        using var queue=new BlockingCollection<byte[]>(2400);
        var capture=Task.Run(()=>{
            try {record(bytes=>{if(!queue.TryAdd(bytes))throw new IOException("Очередь аудио заполнена.");});}
            finally {queue.CompleteAdding();}
        });
        try
        {
            await turn.ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            lock(gate)Consume(p,queue,publish,cancel);
        }
        catch(EndOfStreamException)
        {
            lock(gate)Stop();
            throw new IOException("Движок остановился. Проверьте доступную память.");
        }
        finally {stop.Set();await capture.ConfigureAwait(false);}
    }
}
