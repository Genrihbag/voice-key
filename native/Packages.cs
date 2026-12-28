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

internal sealed partial class Packages
{
    const string Git="https://github.com/ggml-org/whisper.cpp/releases/download/b5907/";
    const string WhisperHub="https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";
    const string ParakeetHub="https://huggingface.co/ggml-org/parakeet-GGUF/resolve/35156454d1a39de06863303dd209fd2bed6ee079/";
    const string GigaHub="https://huggingface.co/ai-babai/gigaam-v4-onnx/resolve/868283a297ad4a85b73ad06a080950d0e0aec07e/ctc-e2e/";
    public static readonly Packages Cpu=new Packages("cpu","CPU",9168428,"ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b","whisper-bin-x64.zip");
    public static readonly Packages Media=new Packages("ffmpeg-9.1","FFmpeg",119467219,"b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd","https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip");
    public static readonly Packages Cuda=new Packages("cuda","NVIDIA CUDA",735571214,"34f872ce724ca1ff0a4afca481853e5ee74250f8cb22153e499f953562846039","whisper-bin-win-cuda-12.4.0-x64.zip");
    public static readonly Packages Ort=new Packages("ort","ONNX Runtime",78127794,"0b38df9af21834e41e73d602d90db5cb06dbd1ca618948b8f1d66d607ac9f3cd","https://github.com/microsoft/onnxruntime/releases/download/v1.23.2/onnxruntime-win-x64-1.23.2.zip");
    public static readonly Packages Giga=new Packages("model.int8.onnx","GigaAM v4 CTC",242080937,"0f61ec8ca69517cb68e24531c5000053b80ab84cf7071cc294571edfae493462");
    public static readonly Packages Frontend=new Packages("preprocessor.onnx","GigaAM Frontend",456066,"16766f24ee0b35f680854a1798e65dfc011fe818094b3e29c9fc3a86871d3a7b");
    public static readonly Packages Tokens=new Packages("tokens.txt","GigaAM Tokens",843,"c6a37fab667d53c37e66835c90083808daa116c3993c5e93ce518b5a3896de6e");
    public static readonly Packages Vad=new Packages("silero_vad.onnx.gz","Silero VAD",1936861,"4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13");
    static readonly Packages[] BuiltIn={
        new Packages("large-v3-turbo","Whisper Large v3 Turbo",1624555275,"1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69"),
        Giga,
        new Packages("small","Whisper Small",487601967,"1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"),
        new Packages("base","Whisper Base",147951465,"60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
        new Packages("large-v3","Whisper Large v3",3095033483,"64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2"),
        new Packages("tiny","Whisper Tiny",77691713,"be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21"),
        new Packages("medium","Whisper Medium",1533763059,"6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208"),
        new Packages("parakeet-tdt-0.6b-v3-q8_0","Parakeet TDT 0.6B v3",668757119,"4d64e9e96c2792186d072fde0034df0ad670cf680a2f53069052ead827fd600e"),
        new Packages("parakeet-tdt-0.6b-v3-f16","Parakeet TDT 0.6B v3",1255897319,"833bffc9513b2cae867ee9e51633cfd11e4d51aaa5597c8ac02159385a2b426f"),
        new Packages("large-v2","Whisper Large v2",3094623691,"9a423fe4d40c82774b6af34115b8b935f34152246eb19e80e376071d3f999487"),
        new Packages("large-v1","Whisper Large v1",3094623691,"7d99f41a10525d0206bddadd86760181fa920438b6b33237e3118ff6c83bb53d"),
        new Packages("tiny-q5_1","Whisper Tiny",32152673,"818710568da3ca15689e31a743197b520007872ff9576237bda97bd1b469c3d7"),
        new Packages("tiny-q8_0","Whisper Tiny",43537433,"c2085835d3f50733e2ff6e4b41ae8a2b8d8110461e18821b09a15c40c42d1cca"),
        new Packages("base-q5_1","Whisper Base",59707625,"422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898"),
        new Packages("base-q8_0","Whisper Base",81768585,"c577b9a86e7e048a0b7eada054f4dd79a56bbfa911fbdacf900ac5b567cbb7d9"),
        new Packages("small-q5_1","Whisper Small",190085487,"ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),
        new Packages("small-q8_0","Whisper Small",264464607,"49c8fb02b65e6049d5fa6c04f81f53b867b5ec9540406812c643f177317f779f"),
        new Packages("medium-q5_0","Whisper Medium",539212467,"19fea4b380c3a618ec4723c3eef2eb785ffba0d0538cf43f8f235e7b3b34220f"),
        new Packages("medium-q8_0","Whisper Medium",823369779,"42a1ffcbe4167d224232443396968db4d02d4e8e87e213d3ee2e03095dea6502"),
        new Packages("large-v2-q5_0","Whisper Large v2",1080732091,"3a214837221e4530dbc1fe8d734f302af393eb30bd0ed046042ebf4baf70f6f2"),
        new Packages("large-v2-q8_0","Whisper Large v2",1656129691,"fef54e6d898246a65c8285bfa83bd1807e27fadf54d5d4e81754c47634737e8c"),
        new Packages("large-v3-q5_0","Whisper Large v3",1081140203,"d75795ecff3f83b5faa89d1900604ad8c780abd5739fae406de19f23ecd98ad1"),
        new Packages("large-v3-turbo-q5_0","Whisper Large v3 Turbo",574041195,"394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2"),
        new Packages("large-v3-turbo-q8_0","Whisper Large v3 Turbo",874188075,"317eb69c11673c9de1e1f0d459b253999804ec71ac4c23c17ecf5fbe24e259a1")
    };
    public static readonly bool Nvidia=File.Exists(Path.Combine(Environment.SystemDirectory,"nvcuda.dll"));
    public static string Root=Path.Combine(Settings.Folder,"b5907");
    public readonly string Id,Title,Url;
    public readonly long Size;
    readonly string hash;
    readonly bool runtime;
    public bool Tiny=>Id.StartsWith("tinyasr-");
    public bool CpuOnly=>this==Giga || Tiny;
    public string Location=>Path.Combine(Root,Tiny?Id+".tzf.gz":runtime||this==Vad||Id.EndsWith(".onnx")||Id=="tokens.txt"?Id:"ggml-"+Id+".bin");
    string Marker=>this==Media?"ffmpeg.exe":Id=="ort"?"onnxruntime.dll":"whisper.dll";
    public bool Installed=>runtime?File.Exists(Path.Combine(Location,Marker)):
        File.Exists(Location)&&new FileInfo(Location).Length==Size;
    public bool Available=>Installed && (Tiny?Vad.Installed:this==Giga ? Ort.Installed && Frontend.Installed && Tokens.Installed : Cpu.Installed);
    public string SizeText=>Size>=1000000000 ? (Size/1000000000.0).ToString("0.##")+" ГБ" : (Size/1000000.0).ToString("0")+" МБ";
    public string Precision=>Tiny?"INT4":this==Giga?"INT8":Source!=null?"GGML":Id.Contains("-q5")?"Q5":Id.Contains("-q8")?"Q8":"FP16";
    public int GpuBudget=>(int)((Size+1048575)/1048576)+2048;
    public override string ToString()=>Precision+"  ·  "+SizeText;
    Packages(string id,string title,long size,string sha,string asset=null)
    {
        Id=id;Title=title;Size=size;hash=sha;runtime=asset!=null;
        Url=id=="silero_vad.onnx.gz"?"https://huggingface.co/TelegramMessenger/TinyASR/resolve/7a22af6ecb5b28aab96afb92be6b528b079a4d7d/models/"+id:
            runtime?(asset.StartsWith("https://")?asset:Git+asset):
            (id.EndsWith(".onnx")||id=="tokens.txt")?GigaHub+id:(id.StartsWith("parakeet-")?ParakeetHub:WhisperHub)+"ggml-"+id+".bin";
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
    static readonly object gpuLock=new object();
    static readonly Stopwatch gpuAge=new Stopwatch();
    static (long total,long free,int load) gpuInfo;
    static long Vram;
    static Packages()
    {
        if(Nvidia)Task.Run(()=>ReadGpu());
    }
    static ulong GetRam()
    {
        var status=new MemoryStatus {Length=(uint)Marshal.SizeOf(typeof(MemoryStatus))};
        return GlobalMemoryStatusEx(ref status)?status.TotalPhysical:0;
    }
    public static (long total,long free,int load) ReadGpu(bool fresh=false)
    {
        if(!Nvidia)return default;
        lock(gpuLock)
        {
            if(!fresh && gpuAge.IsRunning && gpuAge.ElapsedMilliseconds<500)return gpuInfo;
            gpuInfo=GpuQuery();
            if(gpuInfo.total>0)Vram=gpuInfo.total;
            gpuAge.Restart();
            return gpuInfo;
        }
    }
    internal static (long total,long free,int load) ParseGpu(string output)
    {
        var fields=output.Trim().Split(',');
        if(fields.Length!=3 || !long.TryParse(fields[0],out var total) || total<=0 ||
           !long.TryParse(fields[1],out var free) || free<0 || free>total)return default;
        return (total,free,int.TryParse(fields[2],out int load) && load>=0 && load<=100?load:-1);
    }
    static (long total,long free,int load) GpuQuery()
    {
        try
        {
            string exe=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
            if(!File.Exists(exe))return default;
            using var process=Process.Start(new ProcessStartInfo(exe,"--id=0 --query-gpu=memory.total,memory.free,utilization.gpu --format=csv,noheader,nounits") {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
            });
            if(process==null)return default;
            var output=process.StandardOutput.ReadToEndAsync();
            if(!process.WaitForExit(3000)){try{process.Kill();}catch{} return default;}
            if(process.ExitCode!=0)return default;
            return ParseGpu(output.GetAwaiter().GetResult());
        }
        catch{return default;}
    }
    public static long TotalVramMiB=>Vram;
    public static string HardwareInfo=>"ОЗУ: "+(ram==0?"не определена":(ram/1073741824.0).ToString("0.#")+" ГБ")+
        " · CPU: "+Environment.ProcessorCount+
        " · VRAM: "+(Vram==0?"не определена":(Vram/1024.0).ToString("0.#")+" ГБ");
    public static Packages Recommended(bool gpu)
    {
        if(gpu && ram>=12UL*1073741824 && Environment.ProcessorCount>=4 && Vram>=6144)return Models.Single(m=>m.Id=="large-v3-turbo");
        if(!gpu && ram>=4UL*1073741824)return Giga;
        if(ram>=6UL*1073741824 && Environment.ProcessorCount>=4 && (!gpu || Vram>=2048))return Models.Single(m=>m.Id=="small");
        return Models.Single(m=>m.Id=="base");
    }
    // Approximate upper end of each model family's recommended memory range, in GB.
    public (int ram,int vram,string description) Requirements()
    {
        if(Tiny)return (1,0,"Русская речь · CPU · Telegram TinyASR");
        if(Source!=null)return (0,0,"Модель из "+Source.Repo+" · "+Source.Path);
        switch(Id.Split(new[]{"-q"},StringSplitOptions.None)[0])
        {
            case "tiny": return (1,1,"Для слабых ПК, точность ниже.");
            case "medium": return (5,4,"Точнее Small, но медленнее.");
            case "base": return (2,1,"Быстрая и лёгкая, точность ниже.");
            case "model.int8.onnx": return (4,0,"Русская речь, работает на CPU.");
            case "small": return (3,2,"Баланс скорости и точности.");
            case "large-v3-turbo": return (6,6,"Высокая точность и скорость.");
            case "large-v1":
            case "large-v2":
            case "large-v3": return (10,10,"Полная модель, медленнее Turbo.");
            default:
                int gb=Id.EndsWith("q8_0")?4:5;
                return (gb,gb,"Быстрая диктовка без подсказок Whisper.");
        }
    }
    public static Packages Model(Profile p)=>Models.Single(m=>m.Id==p.model);
    public static bool Ready(Profile p)=>p.url!=Profile.Local || (Model(p).Available &&
        (Model(p).CpuOnly || p.acceleration!="cuda" || Cuda.Installed));
    public static bool UseGpu(Profile p)=>p.url==Profile.Local && !Model(p).CpuOnly &&
        (p.acceleration=="cuda" || (p.acceleration=="auto" && Nvidia && Cuda.Installed));

    public async Task Install(IProgress<string> progress,CancellationToken cancel)
    {
        if(Installed)return;
        Directory.CreateDirectory(Root);
        string part=Location+".part";
        long start=File.Exists(part)?new FileInfo(part).Length:0;
        if(start>Size){File.Delete(part);start=0;}
        string title=this==Media?Title:runtime?(Id=="cpu"?"Движок CPU":Id=="ort"?"ONNX Runtime":"Ускорение NVIDIA (CUDA)"):"Модель · "+Title;
        using var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)};
        for(int attempt=1;start<Size && attempt<=3;attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                progress.Report(title+" · "+SizeText+" · ожидание ответа сервера");
                using var req=new HttpRequestMessage(HttpMethod.Get,Url);
                if(start>0)req.Headers.Range=new RangeHeaderValue(start,null);
                using var res=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
                res.EnsureSuccessStatusCode();
                if(res.StatusCode==HttpStatusCode.OK)start=0;
                else if(res.StatusCode!=HttpStatusCode.PartialContent || res.Content.Headers.ContentRange?.From!=start ||
                    res.Content.Headers.ContentRange?.Length!=Size)
                    throw new IOException("Сервер не подтвердил продолжение загрузки.");
                progress.Report(title+" · "+SizeText+" · ожидание данных");
                using var input=await res.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var file=new FileStream(part,start==0?FileMode.Create:FileMode.Append,FileAccess.Write,FileShare.None);
                byte[] buf=new byte[131072];
                var meter=new TransferProgress(title,Size,start,progress);
                while(true)
                {
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    using var abort=timeout.Token.Register(()=>input.Dispose());
                    int n=await input.ReadAsync(buf,0,buf.Length,timeout.Token).ConfigureAwait(false);
                    if(n==0)break;
                    if(start+n>Size)throw new IOException("Неверный размер файла.");
                    file.Write(buf,0,n);
                    start+=n;
                    meter.Report(start);
                }
                if(start!=Size)throw new IOException("Загрузка прервалась.");
            }
            catch(Exception e) when(e is IOException || e is HttpRequestException || e is OperationCanceledException || e is ObjectDisposedException)
            {
                cancel.ThrowIfCancellationRequested();
                start=File.Exists(part)?new FileInfo(part).Length:0;
                if(attempt==3)throw new IOException(title+" · загрузка прервалась. Нажмите «Скачать» ещё раз.",e);
                progress.Report(title+" · повторное подключение ("+(attempt+1)+"/3)");
                await Task.Delay(TimeSpan.FromSeconds(attempt*2),cancel).ConfigureAwait(false);
            }
        }
        progress.Report("Проверка SHA-256 · "+title);
        await Task.Run(()=>VerifyAndInstall(part,cancel),cancel).ConfigureAwait(false);
    }

    public void VerifyAndInstall(string file,CancellationToken cancel)
    {
        using HashAlgorithm sha=Source?.Git==true?(HashAlgorithm)SHA1.Create():SHA256.Create();
        if(Source?.Git==true)
        {
            var header=System.Text.Encoding.ASCII.GetBytes("blob "+Size+"\0");
            sha.TransformBlock(header,0,header.Length,header,0);
        }
        string actual;
        using(var stream=File.OpenRead(file))
        {
            var buf=new byte[262144];
            int n;
            while((n=stream.Read(buf,0,buf.Length))>0)
            {
                cancel.ThrowIfCancellationRequested();
                sha.TransformBlock(buf,0,n,buf,0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(),0,0);
            actual=BitConverter.ToString(sha.Hash).Replace("-","");
        }
        if(!actual.Equals(hash,StringComparison.OrdinalIgnoreCase))
        {
            if(file==Location+".part")File.Delete(file);
            throw new InvalidDataException("Контрольная сумма не совпала. Повторите загрузку.");
        }
        cancel.ThrowIfCancellationRequested();
        if(!runtime)
        {
            if(Source!=null)CheckFormat(file);
            if(File.Exists(Location))File.Replace(file,Location,null);
            else File.Move(file,Location);
            return;
        }
        string temp=Location+".extract."+Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            using(var zip=ZipFile.OpenRead(file))
            {
                foreach(var entry in zip.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(this==Media)
                    {
                        if(entry.Name!="ffmpeg.exe" && entry.Name!="LICENSE")continue;
                    }
                    else if(!entry.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) ||
                        new[]{"llama.dll","SDL2.dll"}.Contains(entry.Name) ||
                        (Id=="ort" && entry.FullName.Replace('\\','/')!="onnxruntime-win-x64-1.23.2/lib/"+entry.Name))continue;
                    entry.ExtractToFile(Path.Combine(temp,Path.GetFileName(entry.Name)),true);
                }
            }
            string marker=Marker;
            if(!File.Exists(Path.Combine(temp,marker)))throw new InvalidDataException("Нет "+marker);
            if(Directory.Exists(Location))
            {
                foreach(string dll in Directory.GetFiles(temp).OrderBy(d=>Path.GetFileName(d)==marker))
                {
                    cancel.ThrowIfCancellationRequested();
                    string destination=Path.Combine(Location,Path.GetFileName(dll));
                    if(!File.Exists(destination))File.Move(dll,destination);
                }
            }
            else Directory.Move(temp,Location);
            if(file==Location+".part")File.Delete(file);
        }
        finally {if(Directory.Exists(temp))Directory.Delete(temp,true);}
    }
}
