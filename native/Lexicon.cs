using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class Lexicon
{
    public const int Tech=-1;
    public static readonly Dictionary<int,string> Names=new Dictionary<int,string>{{Tech,"IT · английские названия"}};
    static readonly Dictionary<int,int> counts=new Dictionary<int,int>();
    static Lexicon()
    {
        using var r=new StreamReader(typeof(Lexicon).Assembly.GetManifestResourceStream("catalog.tsv"));
        string line;
        while((line=r.ReadLine())!=null)
        {
            var cells=line.Split('\t');
            var id=int.Parse(cells[0]);
            Names.Add(id,cells[1]);
            counts.Add(id,int.Parse(cells[2]));
        }
    }
    static string Category(int i)=>"Категория:"+Names[i]+"/ru";
    public static string Source(int i)=>i==Tech?"https://github.com/D3EATHWISH/ustno":"https://ru.wiktionary.org/wiki/"+Category(i).Replace(' ','_');
    public static int Counts(int i)=>counts.TryGetValue(i,out int value)?value:0;
    static string FileName(int i)=>Path.Combine(Packages.Root,"terms-"+i+".txt");
    public static bool Installed(int i)=>Names.ContainsKey(i) && File.Exists(FileName(i));
    public static void Remove(int i){if(Names.ContainsKey(i))File.Delete(FileName(i));}
    public static string[] Load(int i)=>Installed(i)?File.ReadAllLines(FileName(i)):Array.Empty<string>();

    public static async Task<int> Download(int i,CancellationToken cancel,IProgress<string> progress=null)
    {
        if(!Names.ContainsKey(i))throw new ArgumentOutOfRangeException();
        using var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VoiceKey/0.1 (Windows desktop; interactive vocabulary import)");
        if(i==Tech)
        {
            const string address="https://raw.githubusercontent.com/D3EATHWISH/ustno/a9fc781852278b39a9fec930bc31a18fb5f51825/src/techPack.ts";
            using var res=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            var bytes=await ReadBytes(res,Names[i],0,progress,cancel).ConfigureAwait(false);
            using var sha=System.Security.Cryptography.SHA256.Create();
            if(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","")!="86C17D60FF585683020EA0EF53E75A385735D56567A00863D6DA33B2C8188744")
                throw new IOException("Словарь не прошёл проверку.");
            var rows=Regex.Matches(Encoding.UTF8.GetString(bytes),@"\['([^']+)', '([^']+)'\]").Cast<Match>()
                .Select(m=>m.Groups[1].Value+"\t"+m.Groups[2].Value).ToArray();
            if(rows.Length==0)throw new IOException("Словарь пуст.");
            return Store(i,rows);
        }
        string url="https://ru.wiktionary.org/w/api.php?action=query&list=categorymembers&cmnamespace=0&cmprop=title&cmlimit=500&format=json&cmtitle="+Uri.EscapeDataString(Category(i));
        var terms=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        string next="";
        var json=new JavaScriptSerializer();
        int retries=0;
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        long bytesRead=0;
        for(int page=0;page<50;page++)
        {
            using var response=await client.GetAsync(url+next,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
            if((int)response.StatusCode==429 || (int)response.StatusCode==503)
            {
                var delay=response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5*(retries+1));
                if(++retries>3 || delay.TotalSeconds>60)throw new IOException("Викисловарь ограничил загрузку. Попробуйте позже.");
                progress?.Report($"Повтор {retries}/3 через {Math.Ceiling(delay.TotalSeconds)} с · сервер ограничил загрузку");
                await Task.Delay(delay,cancel).ConfigureAwait(false);
                page--;
                continue;
            }
            response.EnsureSuccessStatusCode();
            var body=await ReadBytes(response,Names[i],Counts(i),progress,cancel,bytesRead).ConfigureAwait(false);
            bytesRead+=body.Length;
            var data=json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(body));
            if(!data.TryGetValue("query",out var query))throw new IOException("Викисловарь не вернул список слов.");
            var entries=(System.Collections.IEnumerable)((Dictionary<string,object>)query)["categorymembers"];
            foreach(Dictionary<string,object> entry in entries)
            {
                var word=(string)entry["title"];
                if(Regex.IsMatch(word,@"\A[\p{L}][\p{L}\p{M} .\-]{1,78}[\p{L}]\z"))terms.Add(word);
            }
            if(Counts(i)>0)
            {
                var rate=bytesRead/Math.Max(0.1,elapsed.Elapsed.TotalSeconds);
                var remaining=Math.Max(0,Counts(i)-terms.Count);
                var eta=terms.Count>0?TimeSpan.FromSeconds(remaining*elapsed.Elapsed.TotalSeconds/terms.Count):TimeSpan.Zero;
                var speed=rate>=1000000?$"{rate/1000000:0.0} МБ/с":$"{rate/1000:0.0} КБ/с";
                progress?.Report($"{Names[i]} · {Math.Min(99,terms.Count*100/Counts(i))}% ({terms.Count} / ~{Counts(i)} слов) · {speed} · ~{eta:mm\\:ss}");
            }
            if(!data.TryGetValue("continue",out var more)){next="";break;}
            next="&cmcontinue="+Uri.EscapeDataString((string)((Dictionary<string,object>)more)["cmcontinue"]);
            await Task.Delay(1200,cancel).ConfigureAwait(false);
        }
        if(next!="" || terms.Count==0)throw new IOException("Получен неполный словарь.");
        return Store(i,terms);
    }
    static async Task<byte[]> ReadBytes(HttpResponseMessage response,string title,long terms,IProgress<string> progress,CancellationToken cancel,long initial=0)
    {
        using var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var output=new MemoryStream();
        using var abort=cancel.Register(()=>input.Dispose());
        var buffer=new byte[32768];
        long received=initial,shown=-1;
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var meter=response.Content.Headers.ContentLength.HasValue && terms==0
            ?new TransferProgress(title,response.Content.Headers.ContentLength.Value,initial,progress):null;
        int n;
        while((n=await input.ReadAsync(buffer,0,buffer.Length,cancel).ConfigureAwait(false))!=0)
        {
            if(output.Length+n>1024*1024)throw new IOException("Слишком большой ответ словаря.");
            output.Write(buffer,0,n);received+=n;
            meter?.Report(received);
            var second=Math.Max(0.1,watch.Elapsed.TotalSeconds);
            double unit=(received-initial)/second;
            if(received/32768!=shown)
            {
                shown=received/32768;
                var rate=unit>=1000000?$"{unit/1000000.0:0.0} МБ/с":$"{unit/1000.0:0.0} КБ/с";
                var total=response.Content.Headers.ContentLength;
                var eta=total.HasValue && unit>0? $" · ~{TimeSpan.FromSeconds(Math.Max(0,total.Value-received)/(double)unit):mm\\:ss}":"";
                if(terms==0 && meter==null)progress?.Report($"{title} · {rate}{eta}");
            }
        }
        return output.ToArray();
    }
    static int Store(int i,ICollection<string> terms)
    {
        Directory.CreateDirectory(Packages.Root);
        var file=FileName(i);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllLines(temp,terms,Encoding.UTF8);
            if(File.Exists(file))File.Replace(temp,file,null);
            else File.Move(temp,file);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
        return terms.Count;
    }

    readonly Dictionary<string,string> replacements=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> unfinished=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly string[] personal,topic;
    readonly Regex pattern;
    public Lexicon(string custom,int[] packs,bool tiny=false)
    {
        if(tiny)
        {
            replacements["аср"]="ASR";
            foreach(var name in new[]{"тинни","тини","тинний","тайни","tiny"})
                foreach(var suffix in new[]{"аср","асэр","эй эс ар","asr","acp"})
                {
                    replacements[name+" "+suffix]="TinyASR";
                    replacements[name+suffix]="TinyASR";
                }
        }
        Technology=packs.Contains(Tech) && Installed(Tech);
        if(Technology)
        {
            foreach(var line in Load(Tech))
            {
                var pair=line.Trim().Split('\t');
                if(pair.Length==2)replacements[pair[0]]=pair[1];
            }
        }
        var words=new List<string>();
        foreach(var line in custom.Split('\n').Select(x=>x.Trim()).Where(x=>x!=""))
        {
            var pair=line.Split(new[]{'=','\t'},2);
            if(pair.Any(string.IsNullOrWhiteSpace) || pair.Any(x=>x.Length>100))
                throw new ArgumentException("Словарь: одно слово или «произношение = замена» на строку, до 100 знаков на часть.");
            if(pair.Length==2)replacements[pair[0].Trim()]=pair[1].Trim();
            words.Add(pair.Last().Trim());
        }
        personal=words.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        topic=packs.Where(i=>i!=Tech).SelectMany(Load).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(replacements.Count!=0)
        {
            foreach(var key in replacements.Keys)
                for(int i=key.IndexOf(' ');i>0;i=key.IndexOf(' ',i+1))unfinished.Add(key.Substring(0,i));
            pattern=new Regex(@"(?<![\w/@.])(?:"+string.Join("|",replacements.Keys.OrderByDescending(s=>s.Length).Select(Regex.Escape))+@")(?![\w/@])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
    }
    public bool Technology {get;}
    public string Replace(string text)=>pattern==null?text:pattern.Replace(text,m=>replacements.TryGetValue(m.Value,out var replacement)?replacement:m.Value);
    public string CompleteWords(string prefix)
    {
        if(unfinished.Count==0)return prefix;
        for(int i=Math.Max(0,prefix.Length-100);i<prefix.Length;i++)
            if((i==0 || prefix[i-1]==' ') && unfinished.Contains(prefix.Substring(i)))
                return prefix.Substring(0,i).TrimEnd();
        return prefix;
    }

    public string TinyPrompt()
    {
        // TinyASR accepts up to 64 explicit phrases, rather than a Whisper-style paragraph.
        var terms=personal.Concat(new[]{"TinyASR"});
        if(Technology)terms=terms.Concat(new[]{"React","Docker Compose","TypeScript","nginx","API","GitHub","WebStorm","Redis","PostgreSQL","Proxmox","DentBoard","OpenCode","Whisper"}).Concat(replacements.Values);
        return string.Join("\n",terms.Concat(topic).Distinct(StringComparer.OrdinalIgnoreCase).Take(64));
    }

    // Use relevant entries in the next pass, not thousands of unrelated tokens.
    public string Prompt(string draft)
    {
        var stems=new HashSet<string>(Regex.Matches(draft,@"\p{L}{4,}").Cast<Match>().Select(m=>m.Value.Substring(0,4)),StringComparer.OrdinalIgnoreCase);
        var related=personal.Concat(topic).Where(w=>w.Length>=4 && stems.Contains(w.Substring(0,4)));
        var words=related.Concat(personal).Distinct(StringComparer.OrdinalIgnoreCase).Take(14);
        var sb=new StringBuilder();
        foreach(var word in words)
        {
            if(sb.Length+word.Length>155)break;
            sb.Append(word).Append(", ");
        }
        if(Technology)sb.Append("React, Docker Compose, TypeScript, nginx, API, GitHub, WebStorm, Redis, PostgreSQL, Proxmox, DentBoard, OpenCode, Whisper.");
        return sb.ToString().TrimEnd(' ',',');
    }
}
