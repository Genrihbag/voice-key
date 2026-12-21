using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class Providers
{
    public const string OpenRouter="https://openrouter.ai/api/v1";
    public const string HuggingFace="https://router.huggingface.co/hf-inference/models";
    const string HfCatalog="https://huggingface.co/api/models?pipeline_tag=automatic-speech-recognition&inference_provider=hf-inference&limit=1000";

    public static bool Supported(string url) => url==OpenRouter || url==HuggingFace;

    static JavaScriptSerializer Json() => new JavaScriptSerializer {MaxJsonLength=int.MaxValue};

    public static async Task<string[]> Models(string url,CancellationToken cancel)
    {
        if(!Supported(url)) throw new ArgumentException("Неизвестный облачный провайдер.");
        using var client=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,UseProxy=false}) {
            Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=4*1024*1024
        };
        using var response=await client.GetAsync(url==OpenRouter ? OpenRouter+"/audio/transcriptions/models" : HfCatalog,cancel);
        if(!response.IsSuccessStatusCode)
            throw new IOException("Не удалось получить список моделей: HTTP "+(int)response.StatusCode+".");
        var json=await response.Content.ReadAsStringAsync();
        try
        {
            var serializer=Json();
            object[] items;
            if(url==OpenRouter)
            {
                var root=serializer.Deserialize<Dictionary<string,object>>(json);
                items=((System.Collections.IEnumerable)root["data"]).Cast<object>().ToArray();
            }
            else items=serializer.Deserialize<object[]>(json);
            // shortcut: the public HF catalog is capped at 1000 entries; add safe pagination if it grows.
            if(url==HuggingFace && items.Length>=1000)
                throw new IOException("Список моделей Hugging Face слишком большой; требуется обновление приложения.");
            return items.Cast<Dictionary<string,object>>()
                .Select(item=>item["id"] as string)
                .Where(id=>!string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal).ToArray();
        }
        catch(IOException) { throw; }
        catch(Exception ex) when(ex is ArgumentException || ex is InvalidOperationException || ex is KeyNotFoundException || ex is InvalidCastException || ex is NullReferenceException)
        {
            throw new IOException("Провайдер вернул неверный список моделей.");
        }
    }

    public static async Task<string> Transcribe(Profile profile,byte[] wav,CancellationToken cancel)
    {
        if(profile==null || !Supported(profile.url))
            throw new ArgumentException("Неизвестный облачный провайдер.");
        var url=profile.url;
        if(string.IsNullOrEmpty(profile.secret))throw new IOException("Введите API-ключ провайдера.");
        var model=profile.model;
        if(string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("Выбери модель распознавания.");
        if(wav==null || wav.Length==0)
            throw new ArgumentException("Запись пуста.");
        string endpoint;
        HttpContent body;
        if(url==OpenRouter)
        {
            endpoint=OpenRouter+"/audio/transcriptions";
            var json=Json().Serialize(new {model=model,input_audio=new {data=Convert.ToBase64String(wav),format="wav"}});
            body=new StringContent(json,Encoding.UTF8,"application/json");
        }
        else
        {
            if(!Regex.IsMatch(model,@"\A[A-Za-z0-9][A-Za-z0-9_.-]*(/[A-Za-z0-9][A-Za-z0-9_.-]*)?\z"))
                throw new ArgumentException("Неверное имя модели Hugging Face.");
            endpoint=HuggingFace+"/"+model;
            body=new ByteArrayContent(wav);
            body.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");
        }
        using(body)
        using(var client=profile.Client(120))
        using(var response=await client.PostAsync(endpoint,body,cancel))
        {
            if(!response.IsSuccessStatusCode)
                throw new IOException("Облачный сервис вернул HTTP "+(int)response.StatusCode+". Проверь модель и ключ.");
            var json=await response.Content.ReadAsStringAsync();
            try
            {
                var result=Json().Deserialize<Dictionary<string,object>>(json);
                if(result!=null && result.TryGetValue("text",out var text) && text is string value) return value;
            }
            catch(Exception ex) when(ex is ArgumentException || ex is InvalidOperationException) {}
            throw new IOException("Облачный сервис вернул неверный ответ распознавания.");
        }
    }
}
