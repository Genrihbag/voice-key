using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class Speech
{
    public static string Unsent(string sent, string final)
    {
        if (!final.StartsWith(sent, StringComparison.Ordinal))
            throw new InvalidDataException("Сервер изменил уже вставленный текст. Полная версия доступна в трее.");
        return final.Substring(sent.Length);
    }

    static Task Send(ClientWebSocket socket, object data, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(data));
        return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token);
    }

    static async Task<Dictionary<string,object>> Receive(ClientWebSocket socket, CancellationToken token)
    {
        var buf = new byte[16384];
        using var stream = new MemoryStream();
        while (true)
        {
            var r = await socket.ReceiveAsync(new ArraySegment<byte>(buf), token);
            if (r.MessageType != WebSocketMessageType.Text || stream.Length+r.Count>1048576)
                throw new IOException("Сервер прервал диктовку.");
            stream.Write(buf,0,r.Count);
            if (r.EndOfMessage) break;
        }
        return new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(stream.ToArray()));
    }

    static async Task Listen(ClientWebSocket ws, Action<string,bool,string> publish, CancellationToken token)
    {
        while (true)
        {
            var ev = await Receive(ws,token);
            switch ((string)ev["type"])
            {
                case "transcription.delta": publish((string)ev["delta"],false,null); break;
                case "transcription.done":
                    ev.TryGetValue("review",out var review);
                    publish((string)ev["text"],true,review as string);
                    return;
                default: throw new IOException("Whisper не смог обработать запись.");
            }
        }
    }

    internal static byte[] Wav(MemoryStream buffer)
    {
        var writer=new BinaryWriter(buffer);
        int size=(int)buffer.Length-44;
        buffer.Position=0;
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(size+36);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1);
        writer.Write((short)1); writer.Write(16000); writer.Write(32000); writer.Write((short)2);
        writer.Write((short)16); writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(size);
        return buffer.ToArray();
    }

    static async Task<string> Upload(Profile profile, Action<Action<byte[]>> record, CancellationToken token,Task turn)
    {
        using var buffer = new MemoryStream();
        buffer.Position=44;
        record(bytes=>{
            if(buffer.Length+bytes.Length>8000000) throw new InvalidOperationException("Запись превысила лимит 8 МБ. Разделите диктовку на части.");
            buffer.Write(bytes,0,bytes.Length);
        });
        token.ThrowIfCancellationRequested();
        if(buffer.Length<=44) return "";
        await turn;
        token.ThrowIfCancellationRequested();
#if NATIVE
        if(Providers.Supported(profile.url))
            return await Providers.Transcribe(profile,Wav(buffer),token);
#endif
        using var client=profile.Client(120);
        using var body=new MultipartFormDataContent();
        body.Add(new StringContent(profile.model),"model");
        body.Add(new StringContent("ru"),"language");
        body.Add(new StringContent("json"),"response_format");
        var file=new ByteArrayContent(Wav(buffer));
        file.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");
        body.Add(file,"file","voice.wav");
        using var result=await client.PostAsync(profile.url+"/audio/transcriptions",body,token);
        if(!result.IsSuccessStatusCode) throw new IOException("Сервер вернул HTTP "+(int)result.StatusCode+". Проверь модель и ключ.");
        return (string)new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(await result.Content.ReadAsStringAsync())["text"];
    }

#if NATIVE
    internal static IEnumerable<byte[]> LiveBlocks(IEnumerable<byte[]> source,int interval)
    {
        var buffer=new byte[32*interval];
        int used=0;
        foreach(var data in source)
        {
            for(int offset=0;offset<data.Length;)
            {
                int n=Math.Min(buffer.Length-used,data.Length-offset);
                Buffer.BlockCopy(data,offset,buffer,used,n);
                used+=n;offset+=n;
                if(used!=buffer.Length)continue;
                yield return buffer;
                buffer=new byte[buffer.Length];
                used=0;
            }
        }
        if(used>0){Array.Resize(ref buffer,used);yield return buffer;}
    }

    // HTTP providers bill per request. Send each phrase only once, without overlapping previews.
    internal static async Task CloudLive(IEnumerable<byte[]> blocks,int interval,
        Func<byte[],Task<string>> transcribe,Action<string,bool,string> publish,CancellationToken cancel)
    {
        var pcm=new byte[32000*9];
        var text=new StringBuilder();
        int length=0,quiet=0;
        async Task Flush(int cut)
        {
            cancel.ThrowIfCancellationRequested();
            using var wav=new MemoryStream();
            wav.Position=44;
            wav.Write(pcm,0,cut);
            string phrase=(await transcribe(Wav(wav))).Trim();
            cancel.ThrowIfCancellationRequested();
            if(phrase.Length>0)
            {
                string delta=text.Length==0?phrase:Engine.JoinPhrase(text[text.Length-1],phrase,true);
                text.Append(delta);
                publish(delta,false,null);
            }
            length-=cut;
            Buffer.BlockCopy(pcm,cut,pcm,0,length);
            quiet=0;
        }
        foreach(var block in blocks)
        {
            cancel.ThrowIfCancellationRequested();
            Buffer.BlockCopy(block,0,pcm,length,block.Length);
            length+=block.Length;
            for(int i=0;i<block.Length;i+=640)
            {
                int n=Math.Min(640,block.Length-i);
                long energy=0;
                for(int j=i;j<i+n-1;j+=2){int sample=BitConverter.ToInt16(block,j);energy+=sample*sample;}
                quiet=energy>150L*150*n/2?0:quiet+n;
            }
            if(quiet==length){length=quiet=0;continue;}
            if(quiet>=32*interval && length>=32000)await Flush(length);
            else if(length>=32000*8)await Flush(Engine.QuietCut(pcm,length));
        }
        if(length>0)await Flush(length);
        publish(text.ToString(),true,null);
    }
#endif

    public static async Task Run(Profile profile, Action<Action<byte[]>> record, ManualResetEvent stop,
                                 Action<string,bool,string> publish, CancellationToken cancel, Task turn=null)
    {
        turn=turn??Task.CompletedTask;
#if NATIVE
        if(profile.url==Profile.Local)
        {
            await Engine.Run(profile,record,stop,publish,cancel,turn);
            return;
        }
#endif
        if (profile.protocol=="http")
        {
            publish(await Upload(profile,record,cancel,turn),true,null);
            return;
        }
        using var ws = new ClientWebSocket();
        ws.Options.Proxy = null;
        var key=profile.RequestKey();
        if(key!="") ws.Options.SetRequestHeader("Authorization","Bearer "+key);
        var uri=new Uri((profile.url.StartsWith("https:")?"wss":"ws")+profile.url.Substring(profile.url.IndexOf(':'))+"/realtime");
        // A new recording can start while the previous one is still decoding.
        using var blocks = new BlockingCollection<byte[]>(2400);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var token = timeout.Token;
        var capture = Task.Run(() => {
            try { record(bytes => {
                if (!blocks.TryAdd(bytes)) throw new IOException("Сервер не успевает принимать звук.");
            }); }
            finally { blocks.CompleteAdding(); }
        });
        Task receiver = null;
        try
        {
            await turn;
            token.ThrowIfCancellationRequested();
            var audio=blocks.GetConsumingEnumerable(token);
#if NATIVE
            audio=LiveBlocks(audio,profile.LiveInterval);
            if(Providers.Supported(profile.url))
            {
                await CloudLive(audio,profile.LiveInterval,wav=>Providers.Transcribe(profile,wav,token),publish,token);
                return;
            }
#endif
            timeout.CancelAfter(6000);
            await ws.ConnectAsync(uri,token);
            if ((string)(await Receive(ws,token))["type"]!="session.created")
                throw new IOException("Не удалось открыть сессию распознавания.");
#if NATIVE
            await Send(ws,new { type="session.update", model=profile.model, interval_ms=profile.LiveInterval, confirmations=profile.Confirmations },token);
#else
            await Send(ws,new { type="session.update", model=profile.model },token);
#endif
            timeout.CancelAfter(Timeout.Infinite);
            receiver = Listen(ws,publish,token);
            foreach (var block in audio)
            {
                if (receiver.IsCompleted) { await receiver; return; }
                timeout.CancelAfter(8000);
                await Send(ws,new { type="input_audio_buffer.append", audio=Convert.ToBase64String(block) },token);
                timeout.CancelAfter(Timeout.Infinite);
            }
            await capture;
            timeout.CancelAfter(45000);
            await Send(ws,new { type="input_audio_buffer.commit", final=true },token);
            await receiver;
        }
        finally
        {
            stop.Set();
            timeout.Cancel();
            ws.Abort();
            await capture;
            if (receiver != null && !receiver.IsCompleted)
                try { await receiver; } catch (Exception) when (token.IsCancellationRequested) { }
        }
    }
}
