using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Reflection;

[assembly:AssemblyVersion("0.1.10.0")]
[assembly:AssemblyFileVersion("0.1.10.0")]
internal sealed partial class NativePanel
{
    public Func<bool> CanUpdate;
    public Func<bool> HasPending;
    public Action ExitForUpdate;
    const string Repo="Genrihbag/voice-key";
    const string Releases="https://github.com/"+Repo+"/releases";
    static readonly Version currentVersion=new Version(Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
    public sealed class Release
    {
        public string tag_name {get;set;}
        public string body {get;set;}
        public string published_at {get;set;}
        public string Date=>DateTimeOffset.TryParse(published_at,out var date)?date.ToLocalTime().ToString("dd.MM.yyyy"):"";
        public string Notes=>FormatNotes(body);
        public bool prerelease {get;set;}
        public bool draft {get;set;}
        public Asset[] assets {get;set;}
        public Version Number=>Version.TryParse(tag_name?.TrimStart('v'),out var value)?value:null;
    }
    public sealed class Asset
    {
        public string name {get;set;}
        public string digest {get;set;}
        public long size {get;set;}
    }
    static HttpClient Github()
    {
        var client=new HttpClient {Timeout=TimeSpan.FromSeconds(45),MaxResponseContentBufferSize=8388608};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VoiceKey/"+currentVersion);
        return client;
    }
    internal static async Task<Release[]> GetReleases(CancellationToken cancel)
    {
        using var client=Github();
        using var r=await client.GetAsync("https://api.github.com/repos/"+Repo+"/releases?per_page=20",cancel).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        var json=new JavaScriptSerializer {MaxJsonLength=8388608};
        return json.Deserialize<Release[]>(await r.Content.ReadAsStringAsync().ConfigureAwait(false))
            .Where(x=>!x.draft && !x.prerelease && x.Number!=null && x.tag_name=="v"+x.Number)
            .OrderByDescending(x=>x.Number).ToArray();
    }
    internal static async Task<string> DownloadUpdate(Release release,IProgress<string> progress,CancellationToken cancel)
    {
        const string filename="VoiceKey-Setup.exe";
        var asset=release.assets?.FirstOrDefault(a=>a.name==filename);
        if(asset==null || asset.size<=0 || asset.size>67108864 ||
           !Regex.IsMatch(asset.digest??"",@"\Asha256:[0-9a-f]{64}\z") || release.tag_name!="v"+release.Number)
            throw new InvalidDataException("Нет установщика с контрольной суммой. Откройте страницу версии.");
        using var client=Github();
        using var r=await client.GetAsync(Releases+"/download/"+release.tag_name+"/"+filename,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        var dir=Path.Combine(Packages.Root,"updates",release.tag_name);
        Directory.CreateDirectory(dir);
        string dest=Path.Combine(dir,filename),part=dest+".part";
        try
        {
            var meter=new TransferProgress("VoiceKey",asset.size,0,progress);
            using(var input=await r.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using(var file=File.Create(part))
            {
                byte[] buffer=new byte[65536];
                int n;
                while((n=await input.ReadAsync(buffer,0,buffer.Length,cancel).ConfigureAwait(false))>0)
                {
                    if(file.Length+n>asset.size)throw new InvalidDataException();
                    file.Write(buffer,0,n);
                    meter.Report(file.Length);
                }
                file.Position=0;
                using var sha=SHA256.Create();
                if(file.Length!=asset.size || "sha256:"+BitConverter.ToString(sha.ComputeHash(file)).Replace("-","").ToLowerInvariant()!=asset.digest)
                    throw new InvalidDataException("Контрольная сумма установщика не совпадает.");
            }
            if(File.Exists(dest))File.Replace(part,dest,null);else File.Move(part,dest);
            return dest;
        }
        finally {if(File.Exists(part))File.Delete(part);}
    }
    static string FormatNotes(string body)
    {
        var lines=new List<string>();
        foreach(var raw in (body??"").Replace("\\r\\n","\n").Replace("\\n","\n").Split('\n'))
        {
            string line=raw.Trim().TrimEnd('\\').Trim();
            if(line=="" || line.StartsWith("SHA-256:",StringComparison.OrdinalIgnoreCase))continue;
            line=Regex.Replace(line,@"^#{1,6}\s+","").Replace("**","").Replace("`","");
            line=Regex.Replace(line,@"\[([^\]]+)\]\(https?://[^)]+\)","$1");
            lines.Add(Regex.Replace(line,@"^[-*+]\s+","• "));
        }
        return string.Join("\n",lines);
    }
    bool skipPending;
    bool ReadyToInstall()
    {
        bool ready=CanUpdate() && transfers.Count==0;
        if(ready && (!HasPending() || skipPending))return true;
        skipPending=false;
        var fetch=Get<Button>("FetchUpdate");
        fetch.Tag=ready?"Force":null;
        fetch.IsEnabled=ready;
        Label("UpdateStatus",ready?"В трее остался текст. Скопируйте его перед обновлением. При перезапуске очередь вставки очистится.":
            "Ожидаю завершения диктовки, вставки, обработки файлов и загрузок.");
        return false;
    }
    void InitUpdates()
    {
        Label("Version","VoiceKey "+currentVersion);
        Label("SidebarVersion","v"+currentVersion);
        var cards=Get<ItemsControl>("ReleaseList");
        cards.ItemsSource=new[]{new Release{tag_name="v"+currentVersion,body="Стабильность Live от ×2 до ×5, ускоренная вставка первого слова TinyASR и оценка ошибок WER в тесте скорости."}};
        var check=Get<Button>("CheckUpdate");
        var fetch=Get<Button>("FetchUpdate");
        Release latest=null;
        Get<Button>("Releases").Click+=(s,e)=>Process.Start(new ProcessStartInfo(Releases){UseShellExecute=true});
        check.Click+=async(s,e)=>{
            check.IsEnabled=false;fetch.Visibility=Visibility.Collapsed;
            Label("UpdateStatus","Проверяю GitHub Releases…");
            try
            {
                var releases=await GetReleases(lifetime.Token);
                latest=releases.FirstOrDefault();
                if(latest==null){Label("UpdateStatus","Пока нет опубликованных версий.");return;}
                cards.ItemsSource=releases;
                if(latest.Number>currentVersion)
                {
                    Label("UpdateStatus","Доступна версия "+latest.Number);
                    fetch.Visibility=Visibility.Visible;
                }
                else Label("UpdateStatus","Установлена актуальная версия.");
            }
            catch(Exception){Label("UpdateStatus","GitHub недоступен. Повторите проверку позже.");}
            finally {check.IsEnabled=true;}
        };
        fetch.Click+=async(s,e)=>{
            if(fetch.Tag as string=="Force")
            {
                skipPending=CanUpdate() && transfers.Count==0;
                fetch.IsEnabled=false;
                return;
            }
            skipPending=false;
            check.IsEnabled=fetch.IsEnabled=false;
            try
            {
                Label("UpdateStatus","Скачиваю обновление…");
                var file=await DownloadUpdate(latest,new Progress<string>(v=>Label("UpdateStatus",v)),lifetime.Token);
                while(!ReadyToInstall())await Task.Delay(250,lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                using(var guard=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var hash=SHA256.Create())
                {
                    var digest="sha256:"+BitConverter.ToString(hash.ComputeHash(guard)).Replace("-","").ToLowerInvariant();
                    if(!latest.assets.Any(a=>a.name=="VoiceKey-Setup.exe" && a.digest==digest))
                        throw new InvalidDataException("Установщик изменён после скачивания.");
                    var start=new ProcessStartInfo(file,"/S /UPDATEPID="+Process.GetCurrentProcess().Id){
                        UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)
                    };
                    using var setup=Process.Start(start);
                    if(setup==null)throw new IOException();
                }
                ExitForUpdate();
            }
            catch(Exception ex){Label("UpdateStatus",ex is InvalidDataException?ex.Message:"Не удалось обновить приложение. Откройте релиз на GitHub.");}
            finally {fetch.Tag=null;check.IsEnabled=fetch.IsEnabled=true;}
        };
    }
}
