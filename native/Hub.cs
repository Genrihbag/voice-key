using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class Hub
{
    public bool Git {get;set;}
    public string Repo {get;set;}
    public string Path {get;set;}
    public string Revision {get;set;}
    public string Hash {get;set;}
    public long Size {get;set;}
    internal string Origin=>(Git?"https://github.com/":"https://huggingface.co/")+Repo;
    internal string Url=>(Git?"https://raw.githubusercontent.com/"+Repo+"/":Origin+"/resolve/")+Revision+"/"+Path;
    internal bool Tiny=>Path?.EndsWith(".tzf.gz")==true;
    internal bool Replaces(Hub installed)=>Origin==installed.Origin && Path==installed.Path && Hash!=installed.Hash;
    const string Segment=@"[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,119}";
    static bool ValidRepo(string s)=>Regex.IsMatch(s??"",@"\A"+Segment+"/"+Segment+@"\z");
    internal bool Valid()=>ValidRepo(Repo) && Regex.IsMatch(Revision??"",@"\A[a-f0-9]{40}\z") &&
        Regex.IsMatch(Hash??"",Git?@"\A[a-f0-9]{40}\z":@"\A[a-f0-9]{64}\z") &&
        Size>=1000000 && Size<=(Tiny?134217728L:4000000000L) &&
        Regex.IsMatch(Path??"",@"\A(?:"+Segment+@"/){0,6}(?:en-ru-uk\.tzf\.gz|ggml-"+Segment+@"\.bin)\z") &&
        !Path.Contains(".en.") && !Path.Contains(".en-") && !Path.Contains("parakeet");

    internal static Hub Parse(string input)
    {
        var repo=input.Trim();
        bool git=false;
        if(Uri.TryCreate(repo,UriKind.Absolute,out var uri))
        {
            git=uri.Host=="github.com";
            if(uri.Scheme!="https" || uri.UserInfo!="" || !uri.IsDefaultPort || (!git && uri.Host!="huggingface.co"))
                throw new IOException("Нужна ссылка на huggingface.co или github.com.");
            repo=string.Join("/",uri.AbsolutePath.Trim('/').Split('/').Take(2));
        }
        if(ValidRepo(repo))return new Hub{Repo=repo,Git=git};
        if(repo.Contains("/") || repo.Length<2 || repo.Length>120)throw new IOException("Введите название или ссылку на репозиторий.");
        return null;
    }

    sealed class Entry
    {
        public string id {get;set;}
        public string sha {get;set;}
        public string path {get;set;}
        public string rfilename {get;set;}
        public long size {get;set;}
        public Entry[] tree {get;set;}
        public Entry[] siblings {get;set;}
        public Lfs lfs {get;set;}
    }
    sealed class Lfs { public string sha256 {get;set;} }
    static async Task<T> Fetch<T>(string url,CancellationToken cancel)
    {
        using var client=new HttpClient {Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=4194304};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VoiceKey/1.0");
        client.DefaultRequestHeaders.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{NoCache=true};
        using var response=await client.GetAsync(url,cancel).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)throw new IOException("Каталог недоступен · HTTP "+(int)response.StatusCode);
        return new JavaScriptSerializer{MaxJsonLength=4194304}.Deserialize<T>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
    }
    public static async Task<string[]> Search(string query,CancellationToken cancel)
    {
        var rows=await Fetch<Entry[]>("https://huggingface.co/api/models?pipeline_tag=automatic-speech-recognition&limit=20&search="+Uri.EscapeDataString(query),cancel);
        return rows.Select(x=>x.id).Where(ValidRepo).Distinct()
            .OrderByDescending(id=>id=="TelegramMessenger/TinyASR" || id=="ggerganov/whisper.cpp").ToArray();
    }
    public async Task<Hub[]> Files(CancellationToken cancel)
    {
        if(!ValidRepo(Repo))throw new IOException("Неверный репозиторий.");
        var data=await Fetch<Entry>(Git?"https://api.github.com/repos/"+Repo+"/git/trees/HEAD?recursive=1":
            "https://huggingface.co/api/models/"+Repo+"?blobs=true",cancel).ConfigureAwait(false);
        return (Git?data.tree:data.siblings).Select(x=>new Hub{Git=Git,Repo=Git?Repo:data.id,Revision=data.sha,
            Path=Git?x.path:x.rfilename,Size=x.size,Hash=Git?x.sha:x.lfs?.sha256}).Where(x=>x.Valid()).ToArray();
    }
}

internal sealed partial class Packages
{
    public readonly Hub Source;
    static volatile Packages[] catalog;
    public static Packages[] Models=>catalog??(catalog=LoadCatalog());
    static Packages[] LoadCatalog()
    {
        var models=BuiltIn.ToList();
        if(Directory.Exists(Root))
            foreach(var path in Directory.GetFiles(Root,"*.hub.json"))
            {
                try
                {
                    var source=new JavaScriptSerializer().Deserialize<Hub>(File.ReadAllText(path));
                    if(source==null || !source.Valid())continue;
                    var m=new Packages(source);
                    if(path==m.Location+".hub.json")models.Add(m);
                }
                catch(Exception e) when(e is IOException || e is ArgumentException || e is InvalidOperationException){}
            }
        return models.ToArray();
    }
    Packages(Hub source)
    {
        Source=source;Size=source.Size;hash=source.Hash;Url=source.Url;
        Id=(source.Tiny?"tinyasr-":"hub-")+hash;
        Title=(source.Tiny?"TinyASR · RU":"Whisper · "+Path.GetFileNameWithoutExtension(source.Path))+
            " · "+source.Repo+" · "+hash.Substring(0,8);
    }
    internal static Packages Resolve(Hub source)=>Models.FirstOrDefault(m=>m.hash==source.Hash &&
        (m.Source!=null || m.Url.StartsWith("https://huggingface.co/"+source.Repo+"/",StringComparison.OrdinalIgnoreCase)))??new Packages(source);
    public void Remember()
    {
        if(Source==null || Models.Any(m=>m.Id==Id))return;
        var path=Location+".hub.json";
        File.WriteAllText(path+".tmp",new JavaScriptSerializer().Serialize(Source));
        File.Move(path+".tmp",path);
        catalog=Models.Append(this).ToArray();
    }
    public Hub Tracked=>Source??(Url.StartsWith(WhisperHub)?new Hub{Repo="ggerganov/whisper.cpp",Path=Path.GetFileName(Location),Hash=hash}:null);
    void CheckFormat(string file)
    {
        using var input=File.OpenRead(file);
        using var gzip=Tiny?new GZipStream(input,CompressionMode.Decompress):null;
        using var reader=new BinaryReader((Stream)gzip??input);
        var magic=reader.ReadBytes(4);
        if(!Regex.IsMatch(System.Text.Encoding.ASCII.GetString(magic),Tiny?@"^TZF[1-7]$":"^lmgg$"))
            throw new InvalidDataException("Формат модели не поддерживается.");
    }
}
