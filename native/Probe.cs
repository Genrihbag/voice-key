using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text;

internal static class Probe
{
    public static int Run(string[] args)
    {
        try
        {
            if(Engine.Clean("Субтитры делал DimaTorzok")!="" || Engine.Clean("Готово. Субтитры сделал Дима Таразок.")!="Готово." ||
               Engine.Clean("Включи субтитры для видео.")!="Включи субтитры для видео.")throw new Exception("Credit filter");
            if(!Hotkey.Matches(256|512|65,65,256|512) || Hotkey.Matches(256|65,65,0) || !Hotkey.Matches(163,163,0))
                throw new Exception("Shortcut check");
            if(Engine.Stable("два слова","два слова позже")!="два" ||
               Engine.Remaining("Проверь код","Проверь код. Дальше.")!=". Дальше.")
                throw new Exception("Prefix check");
            if(args.Length<2){NativePanel.Check();return 0;}
            Packages.Root=Path.GetFullPath(args[1]);
            Directory.CreateDirectory(Packages.Root);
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
                if(test.Replace("архи кад, Ревит и докер")!="Archicad, Revit и докер" ||
                   Lexicon.Names.Count!=135 || !test.Prompt("").Contains("BIM"))
                    throw new Exception("Vocabulary error");
                Console.WriteLine("135 catalog entries; local overrides OK");
                return 0;
            }
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
            bool finalOnly=Array.IndexOf(args,"final")>=0;
            var profile=new Profile {model="large-v3-turbo",acceleration=args[2],protocol=finalOnly?"http":"ws"};
            var model=Packages.Model(profile);
            if(!model.Installed)
            {
                var part=model.Location+".part";
                File.Copy("ggml-large-v3-turbo.bin",part,true);
                model.VerifyAndInstall(part,CancellationToken.None);
            }
            foreach(var pkg in new[]{Packages.Cpu,Packages.Cuda})
                if(!pkg.Installed)pkg.VerifyAndInstall(pkg.Id+".zip",CancellationToken.None);
            using var stop=new ManualResetEvent(false);
            var pcm=File.ReadAllBytes(args[3]);
            if(BitConverter.ToInt32(pcm,24)!=16000 || BitConverter.ToInt16(pcm,34)!=16 ||
               BitConverter.ToInt16(pcm,22)!=1 || BitConverter.ToInt32(pcm,36)!=0x61746164)throw new IOException("PCM16 WAV expected");
            var clock=Stopwatch.StartNew();
            Engine.Prepare(profile);
            if(!SpinWait.SpinUntil(()=>Engine.Status.Contains(" · "),60000))throw new Exception(Engine.Status);
            Console.WriteLine(Engine.Status+" ready "+clock.ElapsedMilliseconds);
            string sent="";
            long release=0;
            bool done=false;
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
                    sent+=value;Console.WriteLine("delta "+clock.ElapsedMilliseconds+" ms · "+value.Length);
                }
            },CancellationToken.None)).GetAwaiter().GetResult();
            Console.WriteLine("stop "+(clock.ElapsedMilliseconds-release)+" ms, chars "+sent.Length);
            if(!done || sent.Length==0 || release==0)throw new Exception("Empty result or recording not stopped");
            if(args.Length>4 && args[4]=="synthetic")
            {
                string expected="Проверь, пожалуйста, сколько свободного места осталось на сервере. А потом открой настройки проекта.";
                Console.WriteLine(sent);
                if(sent!=expected)throw new Exception("Transcript differs");
            }
            return 0;
        }
        finally {Engine.Close();}
    }
}
