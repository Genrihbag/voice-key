using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;

internal static class Probe
{
    sealed class Pause : IProgress<string>
    {
        public readonly CancellationTokenSource Source=new CancellationTokenSource();
        public void Report(string value)
        {
            if(value.Contains("%") && !value.Contains("100%"))Source.Cancel();
        }
    }
    public static int Run(string[] args)
    {
        try
        {
            foreach(var pair in new[]{"ае","ьП","и3","5м",",д",".А","»И",")Т",":«","о("})
                if(!Destination.Separate(pair[0],pair[1]))throw new Exception("Missing space: "+pair);
            foreach(var pair in new[]{" а","\nа","\tА","\u00a0Я","о ","о,","а.","г)","«Д","(А","-с","/а","а!"})
                if(Destination.Separate(pair[0],pair[1]))throw new Exception("Extra space: "+pair);
            if(Engine.Clean("Субтитры делал DimaTorzok")!="" || Engine.Clean("Готово. Субтитры сделал Дима Таразок.")!="Готово." ||
               Engine.Clean("Включи субтитры для видео.")!="Включи субтитры для видео.")throw new Exception("Credit filter");
            if(!Hotkey.Matches(256|512|65,65,256|512) || Hotkey.Matches(256|65,65,0) || !Hotkey.Matches(163,163,0))
                throw new Exception("Shortcut check");
            if(Engine.Stable("два слова","два слова позже")!="два" ||
               Engine.Remaining("Проверь код","Проверь код. Дальше.")!=". Дальше.")
                throw new Exception("Prefix check");
            var early=Engine.TinyPrefix("Проверь.","Проверь.",true);
            var later=Engine.TinyPrefix("Проверь, пожалуйста, сколько","Проверь, пожалуйста, сколько времени.",false);
            var correction=new Proofreader.Stream();
            if(early!="Проверь" || Engine.TinyPrefix("Про","Проверь.",true)!="" ||
               Engine.TinyPrefix("Сколько времени.","Сколько времени.",false)!="Сколько" ||
               correction.Push(early,false,true)!=early ||
               correction.Push(Engine.LiveDelta(early,later),false,true)!=", пожалуйста, сколько" ||
               Engine.Remaining(later,"Проверь, пожалуйста, сколько!")!="!")
                throw new Exception("Early Live words and deferred punctuation");
            if(Engine.LiveDelta("Думаю что","Думаю, что пора")!=" пора" ||
               Engine.LiveDelta("Это тест","это тест, продолжаем")!=", продолжаем" ||
               Engine.LiveDelta("Неверное начало этой фразы","Начало этой фразы другое")!=" другое" ||
               Engine.LiveDelta("Раз два","Совсем другой текст")!="")
                throw new Exception("Live preview resync");
            if(!Engine.HasLoop("Проверка связи. Проверка связи.") ||
                !Engine.HasLoop("Приём — прием, приём.") || Engine.HasLoop("Приём. Проверяю звук.") ||
                Engine.Choose("Приём, приём, приём.","Приём, приём.")!="Приём, приём." ||
                Engine.Choose("Готово. Дальше.","Готово.")!="Готово. Дальше." ||
                Engine.Choose("Да, да.","")!="Да, да.")throw new Exception("Repeat recovery");
            if(args.Length<2){Packages.Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"check-models");NativePanel.Check();return 0;}
            Packages.Root=Path.GetFullPath(args[1]);
            Directory.CreateDirectory(Packages.Root);
            if(args.Length==2 || args[2]=="ui"){NativePanel.Check();return 0;}
            if(args[2]=="hub")
            {
                var repo=Hub.Parse(args[3]);
                if(repo==null)
                {
                    var ids=Hub.Search(args[3],CancellationToken.None).GetAwaiter().GetResult();
                    repo=Hub.Parse(ids.First(x=>x=="TelegramMessenger/TinyASR"));
                }
                var files=repo.Files(CancellationToken.None).GetAwaiter().GetResult();
                var tiny=Packages.Resolve(files.First(x=>x.Tiny));
                foreach(var asset in new[]{Packages.Vad,tiny})
                    asset.Install(new Progress<string>(),CancellationToken.None).GetAwaiter().GetResult();
                tiny.Remember();
                Console.WriteLine(tiny.Id);
                return 0;
            }
            if(args[2]=="media")
            {
                if(!Packages.Media.Installed)Packages.Media.VerifyAndInstall(args[3],CancellationToken.None);
                var local=new Profile{model=Packages.Giga.Id,acceleration="cpu"};
                for(int i=4;i<args.Length;i++)
                {
                    var text=NativePanel.CheckMedia(args[i],local,CancellationToken.None).GetAwaiter().GetResult().ToLowerInvariant();
                    if(!text.Contains("сервер") || !text.Contains("проект"))throw new Exception("Incomplete media transcript");
                    Console.WriteLine("OK: "+Path.GetExtension(args[i]));
                }
                if(args.Length>4)
                {
                    int uploads=0;
                    var transcript=NativePanel.CloudMedia(args[4],wav=>{
                        if(wav.Length<45 || BitConverter.ToInt32(wav,40)!=wav.Length-44 ||
                           BitConverter.ToInt32(wav,24)!=16000)throw new IOException("Malformed audio");
                        uploads++;
                        return "Тест.";
                    },CancellationToken.None,null);
                    if(uploads!=1 || transcript!="Тест.")throw new Exception("Cloud audio preparation");
                }
                try
                {
                    NativePanel.CheckMedia(args[3],new Profile{url=Providers.OpenRouter},CancellationToken.None).GetAwaiter().GetResult();
                    throw new Exception("Cloud file processing allowed");
                }
                catch(ArgumentException){}
                return 0;
            }
            if(args[2]=="file-models")
            {
                var seen=new System.Collections.Generic.HashSet<string>();
                foreach(var m in Packages.Models)
                {
                    if(!m.Available)continue;
                    var test=new Profile{model=m.Id,acceleration="auto"};
                    string transcript=NativePanel.CheckMedia(args[3],test,CancellationToken.None).GetAwaiter().GetResult();
                    if(!System.Text.RegularExpressions.Regex.IsMatch(transcript,@"(?is)проверь.+сервер.+проект"))
                        throw new Exception("Missing part of synthetic recording: "+m.Id);
                    Console.WriteLine("OK: "+m.Id+" file transcription");
                    seen.Add(m==Packages.Giga?"giga":m.Id.StartsWith("parakeet")?"parakeet":"whisper");
                }
                if(seen.Count!=3)throw new Exception("Missing engine coverage");
                return 0;
            }
            if(args[2]=="validation")
            {
                var speech=new byte[32000+6400+16000];
                for(int i=1;i<speech.Length;i+=2)if(i<32000 || i>=38400)speech[i]=4;
                var liveBlocks=Speech.LiveBlocks(new[]{speech.Take(3100).ToArray(),speech.Skip(3100).ToArray()},200);
                var uploaded=new System.Collections.Generic.List<byte>();
                int requests=0;
                string deltas="",complete=null;
                Speech.CloudLive(liveBlocks,200,wav=>{
                    uploaded.AddRange(wav.Skip(44));
                    return Task.FromResult(++requests==1?"Привет.":"Проверка.");
                },(text,final,_)=>{if(final)complete=text;else deltas+=text;},CancellationToken.None).GetAwaiter().GetResult();
                if(requests!=2 || !uploaded.SequenceEqual(speech) || complete!="Привет. Проверка." || deltas!=complete)
                    throw new Exception("Cloud Live lost or repeated audio or text");
                if(Hub.Parse("https://huggingface.co/TelegramMessenger/TinyASR?utm_source=test").Repo!="TelegramMessenger/TinyASR" ||
                   !Hub.Parse("https://github.com/dkaraush/tinyasr").Git || Hub.Parse("tinyasr")!=null)
                    throw new Exception("Hub search");
                var item=new Hub{Repo="test/repo",Path="models/en-ru-uk.tzf.gz",Hash=new string('a',64),Revision=new string('b',40),Size=33000000};
                if(!item.Valid())throw new Exception("TinyASR package");
                var previous=new Hub{Repo=item.Repo,Path=item.Path,Hash=item.Hash,Revision=new string('c',40)};
                if(item.Replaces(previous))throw new Exception("Unchanged weights reported as update");
                previous.Hash=new string('d',64);
                if(!item.Replaces(previous))throw new Exception("Missed weights update");
                previous.Path="other/ggml-base.bin";
                if(item.Replaces(previous))throw new Exception("Unrelated weights reported as update");
                foreach(var badPath in new[]{"../ggml-base.bin","ggml-evil.exe","weights.safetensors","en-ru-uk.tzf.gz?x"})
                {
                    item.Path=badPath;
                    if(item.Valid())throw new Exception("Unsafe Hub path");
                }
                if(!Destination.PlainText(new[]{"UnicodeText","ExcludeClipboardContentFromMonitorProcessing"}) ||
                    Destination.PlainText(new[]{"UnicodeText","FileDrop"}))throw new Exception("Clipboard format handling");
                Proofreader.Check();
                NativePanel.CheckHistory(Packages.Root);
                OriginalStore.Check(Packages.Root);
                Console.WriteLine("OK: Live, Final, encrypted history and original export");
                if(Engine.AfterPhrase("Приём.","Прием, приём!")!="приём!" ||
                   Engine.AfterPhrase("Отчёт готов","Отчёт готов, поэтому отправляю.")!=", поэтому отправляю." ||
                   Engine.AfterPhrase("Код готов","Код готов. Проверим?")!=". Проверим?" ||
                   Engine.JoinPhrase('в',"Поэтому отправляю",true)!=", поэтому отправляю" ||
                   Engine.JoinPhrase('в',"И отправляю",true)!=" и отправляю" ||
                   Engine.JoinPhrase('в',"Не забудьте",true)!=". Не забудьте" ||
                   Engine.JoinPhrase('в',"Не забудьте",false)!=" Не забудьте" ||
                   Engine.JoinPhrase('.',"поэтому попробуем",true)!=" Поэтому попробуем" ||
                   Engine.JoinPhrase('в',"Иван",true)!=" Иван" ||
                   Engine.AfterPhrase("Открой проект","Сохрани проект сейчас")!=null ||
                   Engine.AfterPhrase("Привет","Привет.")!=null)throw new Exception("Phrase boundary");
                foreach(string url in new[]{"http://example.org/v1","https://user@example.org/v1","https://example.org/v1?key=value"})
                {
                    try {new Profile{url=url}.Validate();throw new Exception("Unsafe API endpoint");}
                    catch(ArgumentException){}
                }
                if(Providers.Supported(Providers.OpenRouter+".example.org"))throw new Exception("Provider mismatch");
                var invalid=new NativePanel.Release{tag_name="v1.0.0",assets=new[]{
                    new NativePanel.Asset{name="VoiceKey-Setup.exe",size=100,digest="sha256:invalid"}}};
                try {NativePanel.DownloadUpdate(invalid,null,CancellationToken.None).GetAwaiter().GetResult();throw new Exception("Invalid release accepted");}
                catch(InvalidDataException){}
                var bad=Path.GetTempFileName();
                try
                {
                    File.WriteAllText(bad,"truncated");
                    try {Packages.Giga.VerifyAndInstall(bad,CancellationToken.None);throw new Exception("Corrupt model accepted");}
                    catch(InvalidDataException){}
                    try {Packages.Giga.VerifyAndInstall(bad,new CancellationToken(true));throw new Exception("Cancellation ignored");}
                    catch(OperationCanceledException){}
                }
                finally {File.Delete(bad);}
                Console.WriteLine("OK: phrase boundaries, API validation, release metadata, integrity and cancellation");
                return 0;
            }
            if(args[2]=="providers")
            {
                foreach(string url in new[]{Providers.OpenRouter,Providers.HuggingFace})
                {
                    var models=Providers.Models(url,CancellationToken.None).GetAwaiter().GetResult();
                    if(models.Length<1)throw new Exception("Empty model list");
                    Console.WriteLine(url+" · "+models.Length+" · "+models[0]);
                }
                return 0;
            }
            if(args[2]=="resources")
            {
                foreach(int level in new[]{2,3,4,5})
                {
                    var previews=new System.Collections.Generic.Queue<string>();
                    Engine.Confirmed(previews,"Другая версия",level,false,false);
                    for(int i=1;i<=level;i++)
                        if(Engine.Confirmed(previews,"Точная версия",level,false,false)!=(i==level?"Точная":""))
                            throw new Exception("Live stability level "+level);
                }
                if(Engine.WordErrors("Всё, готово!","все готово").errors!=0 ||
                   Engine.WordErrors("Один два три","Один три").errors!=1 ||
                   Engine.WordErrors("Один два три","Один четыре три").errors!=1 ||
                   Engine.WordErrors("Да","да да да").errors!=2 ||
                   Engine.WordErrors(Engine.ReferenceText,"").count!=13)throw new Exception("WER");
                var p=new Profile();
                if(p.budget!=1 || p.idleSeconds!=30)throw new Exception("Default resource profile changed");
                var sample=Packages.ParseGpu("8192, 4100, 0\r\n");
                if(sample.free!=4100 || sample.total!=8192 || sample.load!=0 ||
                   Packages.ParseGpu("8192, 4096, [N/A]").free!=4096 ||
                   Packages.ParseGpu("4096, 8192, 30").free!=0 ||
                   Packages.ParseGpu("N/A").free!=0)throw new Exception("GPU sample");
                if(Engine.PreviewDelay(100,false,20)!=100 || Engine.PreviewDelay(200,false,400)!=1200 ||
                   Engine.PreviewDelay(400,true,80)!=2000 || Engine.PreviewDelay(800,false,100)!=800)
                    throw new Exception("Live timing");
                try
                {
                    Engine.Benchmark(new Profile{url=Providers.OpenRouter},new Progress<string>(),CancellationToken.None);
                    throw new Exception("Remote benchmark allowed");
                }
                catch(InvalidOperationException){}
                Console.WriteLine("OK: GPU readings, Live timing, default timeout and local-only benchmark");
                return 0;
            }
            if(args[2]=="benchmark")
            {
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
                var test=new Profile{model=args[3],acceleration=args[4],idleSeconds=0};
                if(args.Length>6)test.liveConfirmations=int.Parse(args[6]);
                if(args.Length>7)test.liveIntervalMs=int.Parse(args[7]);
                var result=Engine.Benchmark(test,new Progress<string>(),CancellationToken.None);
                if(result.Count<8 || Engine.Device!=(test.acceleration=="cuda"?"GPU":"CPU"))
                    throw new Exception("Benchmark result missing");
                if(Array.IndexOf(args,"report")>=0)
                    foreach(var row in result)Console.WriteLine(row.Key+": "+row.Value);
                test.idleSeconds=1;
                Engine.Prepare(test);
                if(!SpinWait.SpinUntil(()=>Engine.Device=="",5000))throw new Exception("Changed idle timeout ignored");
                Console.WriteLine("OK: benchmark and worker release");
                return 0;
            }
            if(args[2]=="pause")
            {
                var test=new Pause();
                try {Packages.Cpu.Install(test,test.Source.Token).GetAwaiter().GetResult();}
                catch(OperationCanceledException) when(test.Source.IsCancellationRequested){}
                var part=new FileInfo(Packages.Cpu.Location+".part");
                if(!test.Source.IsCancellationRequested || !part.Exists || part.Length==0 || part.Length>=Packages.Cpu.Size)
                    throw new Exception("No partial data");
                Console.WriteLine("Paused at "+part.Length+" bytes");
                Packages.Cpu.Install(new Progress<string>(),CancellationToken.None).GetAwaiter().GetResult();
                if(!Packages.Cpu.Installed || File.Exists(part.FullName))throw new Exception("Resume failed");
                Console.WriteLine("Resume with SHA-256 OK");
                return 0;
            }
            if(args[2]=="updates")
            {
                var releases=NativePanel.GetReleases(CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine("Releases: "+releases.Length);
                if(releases.Length>0)Console.WriteLine(NativePanel.DownloadUpdate(releases[0],null,CancellationToken.None).GetAwaiter().GetResult());
                return 0;
            }
            if(args[2]=="download")
            {
                Packages.Cpu.Install(new Progress<string>(),CancellationToken.None).GetAwaiter().GetResult();
                if(!Packages.Cpu.Installed)throw new IOException("Missing CPU runtime");
                Console.WriteLine("GitHub download and SHA-256 OK");
                return 0;
            }
            if(args[2]=="resume")
            {
                var asset=Packages.Models[0];
                asset.Install(new Progress<string>(),CancellationToken.None).GetAwaiter().GetResult();
                if(!asset.Installed)throw new IOException("Missing model");
                Console.WriteLine("Hugging Face download and SHA-256 OK");
                return 0;
            }
            if(args[2]=="words")
            {
                var test=new Lexicon("архи кад = Archicad\nРевит\tRevit\nBIM",Array.Empty<int>());
                var tinyWords=new Lexicon("архи кад = Archicad\nтини аср = Свой термин\nМой проект",Array.Empty<int>(),true);
                if(tinyWords.Replace("Тинни АСР, Тинни ACP. Тини АСР!")!="TinyASR, TinyASR. Свой термин!" ||
                   tinyWords.CompleteWords("Открой архи")!="Открой" || tinyWords.CompleteWords("Открой Archicad")!="Открой Archicad" ||
                   !tinyWords.TinyPrompt().Split('\n').Contains("Мой проект"))throw new Exception("TinyASR dictionary");
                if(test.Replace("архи кад, Ревит и докер")!="Archicad, Revit и докер" ||
                   Lexicon.Names.Count!=135 || !test.Prompt("").Contains("BIM"))
                    throw new Exception("Vocabulary error");
                Console.WriteLine("135 catalog entries; local overrides OK");
                return 0;
            }
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
            bool finalOnly=Array.IndexOf(args,"final")>=0;
            var profile=new Profile {model=args.Length>6?args[6]:"large-v3-turbo",acceleration=args[2],protocol=finalOnly?"http":"ws"};
            if(Array.IndexOf(args,"eco")>=0)profile.budget=0;
            var model=Packages.Model(profile);
            if(!model.Installed && profile.model=="large-v3-turbo")
            {
                var part=model.Location+".part";
                File.Copy("ggml-large-v3-turbo.bin",part,true);
                model.VerifyAndInstall(part,CancellationToken.None);
            }
            if(model==Packages.Giga)
            {
                if(!Packages.Ort.Installed)Packages.Ort.VerifyAndInstall(Path.Combine(Packages.Root,"ort.zip"),CancellationToken.None);
            }
            else if(!model.Tiny)foreach(var pkg in new[]{Packages.Cpu,Packages.Cuda})
                if(!pkg.Installed || (model.Id.StartsWith("parakeet") && !File.Exists(Path.Combine(pkg.Location,"parakeet.dll"))))
                    pkg.VerifyAndInstall(pkg.Id+".zip",CancellationToken.None);
            if(!Packages.Ready(profile))throw new IOException("Model unavailable");
            using var stop=new ManualResetEvent(false);
            var pcm=File.ReadAllBytes(args[3]);
            if(BitConverter.ToInt32(pcm,24)!=16000 || BitConverter.ToInt16(pcm,34)!=16 ||
               BitConverter.ToInt16(pcm,22)!=1 || BitConverter.ToInt32(pcm,36)!=0x61746164)throw new IOException("PCM16 WAV expected");
            var clock=Stopwatch.StartNew();
            Engine.Prepare(profile);
            if(Engine.Device!="")throw new Exception("Worker started before dictation");
            string sent="";
            long release=0;
            bool done=false,partial=false;
            clock.Restart();
            Task.Run(()=>Speech.Run(profile,send=>{
                for(int i=44;i<pcm.Length;i+=3200)
                {
                    var part=new byte[Math.Min(3200,pcm.Length-i)];
                    Buffer.BlockCopy(pcm,i,part,0,part.Length);
                    if(args[2]=="cuda")Thread.Sleep(100);
                    send(part);
                }
                release=clock.ElapsedMilliseconds;
            },stop,(value,final,review)=>{
                if(final){sent+=Speech.Unsent(sent,value);done=true;}
                else {
                    if(finalOnly)throw new Exception("Final must not publish partial text");
                    if(value.Length>0)partial=true;
                    sent+=value;Console.WriteLine("delta "+clock.ElapsedMilliseconds+" ms · "+value.Length);
                }
            },CancellationToken.None)).GetAwaiter().GetResult();
            Console.WriteLine(Engine.Status+" · stop "+(clock.ElapsedMilliseconds-release)+" ms, chars "+sent.Length);
            if(!done || sent.Length==0 || release==0)throw new Exception("Empty result or recording not stopped");
            if(args.Length>4 && args[4]=="synthetic")
            {
                if(!finalOnly && !partial)throw new Exception("No Live output");
                string expected=Engine.ReferenceText;
                Console.WriteLine(sent);
                string Normalize(string s)=>System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(),@"[^\p{L}]","");
                if(Normalize(sent)!=Normalize(expected))throw new Exception("Transcript differs");
            }
            if(Array.IndexOf(args,"idle")>=0 && !SpinWait.SpinUntil(()=>Engine.Device=="",35000))throw new Exception("Idle worker not released");
            return 0;
        }
        finally {Engine.Close();}
    }
}
