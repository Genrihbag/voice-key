using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class Profile
{
#if NATIVE
    public const string Local = "native";
    public string acceleration {get;set;}="auto";
    public int budget {get;set;}=1;
    public int idleSeconds {get;set;}=30;
    public int liveIntervalMs {get;set;}=100;
    public int liveConfirmations {get;set;}=3;
    internal int Confirmations=>liveConfirmations>=2 && liveConfirmations<=5?liveConfirmations:3;
    internal int LiveInterval=>liveIntervalMs==200 || liveIntervalMs==400 || liveIntervalMs==800?liveIntervalMs:100;
    internal bool fileInput;
    public string dictionary {get;set;}="";
    public int[] topics {get;set;}=Array.Empty<int>();
#else
    public const string Local = "http://127.0.0.1:8002/v1";
#endif
    public string url { get; set; } = Local;
    public string model { get; set; } = "whisper-progressive";
    public string protocol { get; set; } = "ws";
    public string secret { get; set; } = "";

    public string Key()
    {
        return string.IsNullOrEmpty(secret) ? "" :
            Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(secret),null,DataProtectionScope.CurrentUser));
    }

#if NATIVE
    public string RequestKey() => Key();
#else
    public string RequestKey() => url==Local
        ? File.ReadAllText(Path.Combine(Settings.Folder,"gpu.token")).Trim() : Key();
#endif

    public void SetKey(string value)
    {
        if (value.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)) value=value.Substring(7).Trim();
        if (value.Length>2048 || value.Contains("\r") || value.Contains("\n"))
            throw new ArgumentException("Проверь API-ключ.");
        secret = value=="" ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value),null,DataProtectionScope.CurrentUser));
    }

    public void Validate()
    {
#if NATIVE
        if(url==Local)return;
#endif
        if (!Uri.TryCreate(url,UriKind.Absolute,out var address) || address.UserInfo!="" ||
            address.Query!="" || address.Fragment!="" || (address.Scheme!="http" && address.Scheme!="https"))
            throw new ArgumentException("Укажите базовый адрес API, включая /v1.");
        if (address.Scheme=="http" && !address.IsLoopback)
        {
            if (!IPAddress.TryParse(address.Host,out var ip)) throw new ArgumentException("Для внешнего API нужен HTTPS.");
            var b=ip.GetAddressBytes();
            if (b.Length!=4 || !(b[0]==10 || (b[0]==192 && b[1]==168) || (b[0]==172 && b[1]>=16 && b[1]<=31)))
                throw new ArgumentException("Для внешнего API нужен HTTPS.");
        }
        url=address.AbsoluteUri.TrimEnd('/');
        if (protocol!="http" && protocol!="ws") throw new ArgumentException("Неизвестный протокол.");
    }

    public HttpClient Client(int seconds)
    {
        var client = new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,UseProxy=false}) {
            Timeout=TimeSpan.FromSeconds(seconds), MaxResponseContentBufferSize=1024*1024
        };
        var key=RequestKey();
        if (key!="") client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
        return client;
    }
}

internal sealed class Settings
{
#if NATIVE
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VoiceKeyNative");
#else
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VoiceKey");
#endif
    static readonly string FileName=Path.Combine(Folder,"settings.json");
    public static readonly Dictionary<int,string> Keys = new Dictionary<int,string> {
        [163]="Правый Ctrl",[165]="Правый Alt",[145]="Scroll Lock",[19]="Pause",[119]="F8",[120]="F9",[121]="F10",[122]="F11",[123]="F12",[124]="F13"
    };
#if NATIVE
    public Dictionary<string,Profile> profiles { get; set; } = new Dictionary<string,Profile> { ["Локально"]=new Profile {model="large-v3-turbo"} };
    public string current { get; set; }="Локально";
    public bool keepHistory {get;set;}=true;
    public int historyDays {get;set;}
    public string fileModel {get;set;}="";
    public string[] routerModels {get;set;}=Array.Empty<string>();
    public const string RouterPrefix="openrouter:";
    public bool RouterConnected=>profiles.TryGetValue("OpenRouter",out var p) &&
        p.url==Providers.OpenRouter && !string.IsNullOrEmpty(p.secret);
    public Profile FileProfile()
    {
        if(fileModel.StartsWith(RouterPrefix,StringComparison.Ordinal))
        {
            if(!RouterConnected)throw new InvalidOperationException("Подключите OpenRouter в настройках.");
            return new Profile {url=Providers.OpenRouter,model=fileModel.Substring(RouterPrefix.Length),
                protocol="http",secret=profiles["OpenRouter"].secret};
        }
        var local=profiles["Локально"];
        return new Profile {model=fileModel,acceleration=local.acceleration,budget=local.budget,idleSeconds=local.idleSeconds,
            dictionary=local.dictionary,topics=local.topics,protocol="http",fileInput=true};
    }
    public bool proofreading {get;set;}
    public bool liveProofreading {get;set;}
    public bool cursorStatus {get;set;}
#else
    public Dictionary<string,Profile> profiles { get; set; } = new Dictionary<string,Profile> { ["Docker"]=new Profile() };
    public string current { get; set; }="Docker";
#endif
    public int key { get; set; }=163;
    public bool hold { get; set; }=true;
    public bool sounds { get; set; }=true;
#if !NATIVE
    public bool indicator { get; set; }=true;
#endif
    public int device { get; set; }=-1;
    public string output { get; set; }="paste";
    public Profile Active() => profiles[current];
    public static Settings Load(string path=null)
    {
        path=path??FileName;
        if (!File.Exists(path)) return new Settings();
        var value=new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path));
#if NATIVE
        if (!Hotkey.Valid(value.key))value.key=163;
        if(!value.profiles.TryGetValue("Локально",out var local) || local.url!=Profile.Local)
            throw new InvalidDataException("Проверьте локальный профиль VoiceKey.");
        if(string.IsNullOrEmpty(value.fileModel) && Packages.Model(local).Available)value.fileModel=local.model;
        if(value.current=="OpenRouter" && value.Active().url!=Providers.OpenRouter ||
           value.current=="Hugging Face" && value.Active().url!=Providers.HuggingFace)
            throw new InvalidDataException("Адрес провайдера изменён.");
#else
        if (!Keys.ContainsKey(value.key)) throw new InvalidDataException("Проверь горячую клавишу в settings.json.");
#endif
        value.Active().Validate();
        return value;
    }
    public void Save(string path=null)
    {
        path=path??FileName;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var tmp=path+".tmp";
        File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this));
        if (File.Exists(path)) File.Replace(tmp,path,null);
        else File.Move(tmp,path);
    }
}
