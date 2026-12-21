using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal sealed class Packages
{
    const string Git="https://github.com/ggml-org/whisper.cpp/releases/download/b5907/";
    const string Hub="https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";
    const string ParakeetHub="https://huggingface.co/ggml-org/parakeet-GGUF/resolve/35156454d1a39de06863303dd209fd2bed6ee079/";
    public static readonly Packages Cpu=new Packages("cpu","CPU",9168428,"ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b","whisper-bin-x64.zip");
    public static readonly Packages Cuda=new Packages("cuda","NVIDIA CUDA",735571214,"34f872ce724ca1ff0a4afca481853e5ee74250f8cb22153e499f953562846039","whisper-bin-win-cuda-12.4.0-x64.zip");
    public static readonly Packages[] Models={
        new Packages("large-v3-turbo","Whisper Turbo",1624555275,"1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69"),
        new Packages("small","Whisper Small",487601967,"1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"),
        new Packages("base","Whisper Base",147951465,"60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
        new Packages("large-v3","Whisper Large v3",3095033483,"64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2"),
        new Packages("parakeet-tdt-0.6b-v3-q8_0","Parakeet TDT 0.6B v3 Q8 (экспериментальная)",668757119,"4d64e9e96c2792186d072fde0034df0ad670cf680a2f53069052ead827fd600e"),
        new Packages("parakeet-tdt-0.6b-v3-f16","Parakeet TDT 0.6B v3 F16 (экспериментальная)",1255897319,"833bffc9513b2cae867ee9e51633cfd11e4d51aaa5597c8ac02159385a2b426f")
    };
    public static readonly bool Nvidia=File.Exists(Path.Combine(Environment.SystemDirectory,"nvcuda.dll"));
    public static string Root=Path.Combine(Settings.Folder,"b5907");
    public readonly string Id,Title,Url;
    public readonly long Size;
    readonly string hash;
    readonly bool runtime;
    public string Location=>Path.Combine(Root,runtime?Id:"ggml-"+Id+".bin");
    public bool Installed=>runtime?File.Exists(Path.Combine(Location,"whisper.dll")):
        File.Exists(Location)&&new FileInfo(Location).Length==Size;
    public string SizeText=>Size>=1000000000 ? (Size/1000000000.0).ToString("0.##")+" ГБ" : (Size/1000000.0).ToString("0")+" МБ";
    public override string ToString()=>Title+"  ·  "+SizeText;
    Packages(string id,string title,long size,string sha,string asset=null)
    {
        Id=id;Title=title;Size=size;hash=sha;runtime=asset!=null;
        Url=runtime?Git+asset:(id.StartsWith("parakeet-")?ParakeetHub:Hub)+"ggml-"+id+".bin";
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Auto)]
    struct MemoryStatus
    {
        public uint Length,Load;
        public ulong TotalPhysical,AvailablePhysical,TotalPageFile,AvailablePageFile,TotalVirtual,AvailableVirtual,AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    static readonly ulong ram=GetRam();
    static readonly Task<long> vram=Task.Run(()=>GetVram());
    static ulong GetRam()
    {
        var status=new MemoryStatus {Length=(uint)Marshal.SizeOf(typeof(MemoryStatus))};
        return GlobalMemoryStatusEx(ref status)?status.TotalPhysical:0;
    }
    static long GetVram()
    {
        try
        {
            string exe=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
            if(!File.Exists(exe))return 0;
            using var process=Process.Start(new ProcessStartInfo(exe,"--query-gpu=memory.total --format=csv,noheader,nounits") {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
            });
            if(process==null)return 0;
            var output=process.StandardOutput.ReadToEndAsync();
            if(!process.WaitForExit(1000)){try{process.Kill();}catch{} return 0;}
            if(process.ExitCode!=0)return 0;
            long minimum=long.MaxValue;
            foreach(string line in output.GetAwaiter().GetResult().Split('\n'))
                if(long.TryParse(line.Trim(),out long value) && value>0)minimum=Math.Min(minimum,value);
            return minimum==long.MaxValue?0:minimum;
        }
        catch{return 0;}
    }
    static long Vram=>vram.Status==TaskStatus.RanToCompletion?vram.Result:0;
    public static string HardwareInfo=>"ОЗУ: "+(ram==0?"не определена":(ram/1073741824.0).ToString("0.#")+" ГБ")+
        " · логических процессоров: "+Environment.ProcessorCount+
        " · NVIDIA VRAM: "+(Vram==0?"не определена":(Vram/1024.0).ToString("0.#")+" ГБ");
    public static Packages Recommended(bool gpu)
    {
        if(gpu && ram>=12UL*1073741824 && Environment.ProcessorCount>=4 && Vram>=6144)return Models[0];
        if(ram>=6UL*1073741824 && Environment.ProcessorCount>=4 && (!gpu || Vram>=2048))return Models[1];
        return Models[2];
    }
    public string Details(bool gpu)
    {
        string memory,quality;
        switch(Id)
        {
            case "base": memory="ОЗУ ≈ 1–2 ГБ, VRAM ≈ 1 ГБ"; quality="Быстрая и лёгкая; точность ниже."; break;
            case "small": memory="ОЗУ ≈ 2–3 ГБ, VRAM ≈ 2 ГБ"; quality="Баланс скорости и точности; сложная речь распознаётся хуже."; break;
            case "large-v3-turbo": memory="ОЗУ ≈ 4–6 ГБ, VRAM ≈ 4–6 ГБ"; quality="Высокая точность и скорость; требовательна к памяти."; break;
            case "large-v3": memory="ОЗУ ≈ 6–10 ГБ, VRAM ≈ 8–10 ГБ"; quality="Высокая точность; медленнее и требует больше памяти."; break;
            default: memory=Id.EndsWith("q8_0")?"ОЗУ ≈ 2–4 ГБ, VRAM ≈ 2–4 ГБ":"ОЗУ ≈ 3–5 ГБ, VRAM ≈ 3–5 ГБ"; quality="Экспериментальная модель; совместимость и качество не проверены."; break;
        }
        return memory+" · диск ≈ "+SizeText+" (без среды выполнения) · "+quality+
            (gpu?" Для CUDA нужна совместимая NVIDIA и свободная VRAM.":" На CPU скорость зависит от процессора.");
    }
    public static Packages Model(Profile p)=>Models.Single(m=>m.Id==p.model);
    public static bool Ready(Profile p)=>p.url!=Profile.Local || (Model(p).Installed && Cpu.Installed &&
        (p.acceleration!="cuda" || Cuda.Installed));
    public static bool UseGpu(Profile p)=>p.acceleration=="cuda" || (p.acceleration=="auto" && Nvidia && Cuda.Installed);

    public async Task Install(IProgress<string> progress,CancellationToken cancel)
    {
        if(Installed)return;
        Directory.CreateDirectory(Root);
        string part=Location+".part";
        long start=File.Exists(part)?new FileInfo(part).Length:0;
        if(start>Size){File.Delete(part);start=0;}
        if(start<Size)
        {
            using var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)};
            using var req=new HttpRequestMessage(HttpMethod.Get,Url);
            if(start>0)req.Headers.Range=new RangeHeaderValue(start,null);
            using var res=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            if(res.StatusCode==HttpStatusCode.OK)start=0;
            else if(res.StatusCode!=HttpStatusCode.PartialContent || res.Content.Headers.ContentRange?.From!=start)
                throw new IOException("Сервер не подтвердил продолжение загрузки.");
            using var input=await res.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var file=new FileStream(part,start==0?FileMode.Create:FileMode.Append,FileAccess.Write,FileShare.None);
            using var abort=cancel.Register(()=>input.Dispose());
            byte[] buf=new byte[131072];
            var meter=new TransferProgress(Title,Size,start,progress);
            meter.Report(start);
            int n;
            while((n=await input.ReadAsync(buf,0,buf.Length,cancel).ConfigureAwait(false))!=0)
            {
                start+=n;
                if(start>Size)throw new IOException("Неверный размер файла.");
                file.Write(buf,0,n);
                meter.Report(start);
            }
            if(start!=Size)throw new IOException("Загрузка прервалась. Нажмите «Скачать» ещё раз.");
        }
        progress.Report("Проверка SHA-256 · "+Title);
        await Task.Run(()=>VerifyAndInstall(part,cancel),cancel).ConfigureAwait(false);
    }

    public void VerifyAndInstall(string file,CancellationToken cancel)
    {
        using var sha=SHA256.Create();
        string actual;
        using(var stream=File.OpenRead(file))actual=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        if(!actual.Equals(hash,StringComparison.OrdinalIgnoreCase))
        {
            if(file==Location+".part")File.Delete(file);
            throw new InvalidDataException("Контрольная сумма не совпала. Повторите загрузку.");
        }
        cancel.ThrowIfCancellationRequested();
        if(!runtime)
        {
            if(File.Exists(Location))File.Replace(file,Location,null);
            else File.Move(file,Location);
            return;
        }
        string temp=Location+".extract";
        Directory.CreateDirectory(temp);
        using(var zip=ZipFile.OpenRead(file))
            foreach(var entry in zip.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if(!entry.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) ||
                    new[]{"llama.dll","SDL2.dll"}.Contains(entry.Name))continue;
                entry.ExtractToFile(Path.Combine(temp,Path.GetFileName(entry.Name)),true);
            }
        if(!File.Exists(Path.Combine(temp,"whisper.dll")))throw new InvalidDataException("Нет whisper.dll");
        Directory.Move(temp,Location);
        if(file==Location+".part")File.Delete(file);
    }
}
