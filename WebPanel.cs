using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class WebPanel : IDisposable
{
    const string Root = "http://localhost:17864/";
    readonly string token=Guid.NewGuid().ToString("N");
    readonly HttpListener server=new HttpListener();
    readonly Func<Settings> read;
    readonly Action<Settings> apply;
    readonly Func<string> status;
    readonly byte[] html;
    public WebPanel(Func<Settings> read, Action<Settings> apply, Func<string> status)
    {
        this.read=read; this.apply=apply; this.status=status;
        using var page=Assembly.GetExecutingAssembly().GetManifestResourceStream("settings.html");
        using var buf=new MemoryStream();
        page.CopyTo(buf); html=buf.ToArray();
        server.Prefixes.Add(Root);
    }

    public void Open()
    {
        if(!server.IsListening)
        {
            server.Start();
            _=Task.Run(Serve);
        }
        Process.Start(new ProcessStartInfo(Root+"#"+token){UseShellExecute=true});
    }

    async Task Serve()
    {
        while(server.IsListening)
        {
            try { var ctx=await server.GetContextAsync(); _=Respond(ctx); }
            catch(HttpListenerException) { return; }
            catch(ObjectDisposedException) { return; }
        }
    }

    sealed class Edit
    {
        public string id { get; set; }
        public string url { get; set; }
        public string model { get; set; }
        public string protocol { get; set; }
        public string password { get; set; }
        public bool forget { get; set; }
        public bool create { get; set; }
        public int key { get; set; }
        public bool hold { get; set; }
        public int device { get; set; }
        public bool sounds { get; set; }
        public bool indicator { get; set; }
        public string output { get; set; }
    }

    async Task<object> Command(string path,HttpListenerRequest req)
    {
        var json=new JavaScriptSerializer();
        var cfg=read();
        if(path=="/status") return new {status=status()};
        if(path=="/settings") return new {
            cfg.current,cfg.key,cfg.hold,cfg.device,cfg.sounds,cfg.indicator,cfg.output,
            devices=Microphone.Devices(), keys=Settings.Keys.Select(p=>new {id=p.Key,label=p.Value}),
            profiles=cfg.profiles.Select(p=>new {id=p.Key,p.Value.url,p.Value.model,p.Value.protocol,hasKey=p.Value.secret!=""})
        };
        if(req.HttpMethod!="POST" || req.Headers["Origin"]!=Root.TrimEnd('/') ||
            req.ContentLength64<1 || req.ContentLength64>16384) throw new ArgumentException("Неверный запрос.");
        using var reader=new StreamReader(req.InputStream,Encoding.UTF8);
        var edit=json.Deserialize<Edit>(await reader.ReadToEndAsync());
        var id=(edit.id??"").Trim();
        var profile=new Profile {url=(edit.url??"").Trim(),model=(edit.model??"").Trim(),protocol=edit.protocol};
        profile.Validate();
        bool exists=cfg.profiles.TryGetValue(id,out var old);
        if(edit.create && exists) throw new ArgumentException("Профиль с таким названием уже есть.");
        if(!edit.create && !exists) throw new ArgumentException("Обнови страницу настроек.");
        if(!string.IsNullOrWhiteSpace(edit.password)) profile.SetKey(edit.password.Trim());
        else if(exists && !edit.forget && old.url==profile.url) profile.secret=old.secret;
        if(path=="/models")
        {
            using var client=profile.Client(8);
            using var response=await client.GetAsync(profile.url+"/models");
            if(!response.IsSuccessStatusCode) throw new ArgumentException("HTTP "+(int)response.StatusCode+" — проверь адрес и API-ключ.");
            var data=json.Deserialize<Dictionary<string,object>>(await response.Content.ReadAsStringAsync());
            var models=((System.Collections.IEnumerable)data["data"]).Cast<Dictionary<string,object>>()
                .Select(m=>(string)m["id"]).Where(m=>!string.IsNullOrWhiteSpace(m)).Distinct().Take(250).ToArray();
            if(models.Length==0) throw new ArgumentException("Список пуст. Модель можно ввести вручную.");
            return new {models};
        }
        if(path!="/save" || id.Length<1 || id.Length>48 || profile.model.Length<1 || profile.model.Length>200)
            throw new ArgumentException("Укажи название подключения и модель.");
        if(!Settings.Keys.ContainsKey(edit.key) || !Microphone.Devices().ContainsKey(edit.device.ToString()) ||
            !new[]{"paste","shift","type"}.Contains(edit.output)) throw new ArgumentException("Проверь микрофон, клавишу и способ вставки.");
        if(profile.url==Profile.Local && (profile.protocol=="ws" ? !new[]{"whisper-final","whisper-progressive"}.Contains(profile.model) : profile.model!="large-v3-turbo"))
            throw new ArgumentException("Для GPU выбери whisper-progressive или whisper-final в потоке, large-v3-turbo для HTTP.");
        var next=new Settings { profiles=new Dictionary<string,Profile>(cfg.profiles),current=id,
            key=edit.key,hold=edit.hold,device=edit.device,sounds=edit.sounds,indicator=edit.indicator,output=edit.output };
        next.profiles[id]=profile;
        apply(next);
        return new {ok=true};
    }

    async Task Respond(HttpListenerContext ctx)
    {
        try
        {
            using var res=ctx.Response;
            var req=ctx.Request;
            res.Headers["Cache-Control"]="no-store";
            res.Headers["X-Frame-Options"]="DENY";
            res.Headers["Content-Security-Policy"]="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            if(!IPAddress.IsLoopback(req.RemoteEndPoint.Address) || req.UserHostName!="localhost:17864")
            { res.StatusCode=403;return; }
            byte[] data;
            if(req.Url.AbsolutePath=="/" && req.HttpMethod=="GET")
            {res.ContentType="text/html; charset=utf-8";data=html;}
            else
            {
                if(req.Headers["X-VoiceKey"]!=token) { res.StatusCode=403;return; }
                res.ContentType="application/json; charset=utf-8";
                object body;
                try { body=await Command(req.Url.AbsolutePath,req); }
                catch(Exception e)
                {
                    res.StatusCode=400;
                    body=new {error=e is ArgumentException || e is IOException ? e.Message : "Нет ответа. Проверь адрес, ключ и доступность сервера."};
                }
                data=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
            }
            res.ContentLength64=data.Length;
            await res.OutputStream.WriteAsync(data,0,data.Length);
        }
        catch(Exception ex) when(ex is HttpListenerException || ex is IOException || ex is ObjectDisposedException) { }
    }
    public void Dispose()=>server.Close();
}
