using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

internal static class Probe
{
    public static int Run(string[] args)
    {
        if(Speech.Unsent("А","А Б")!=" Б")throw new Exception("Duplicate text");
        try {Speech.Unsent("Уже вставлено","Замена");throw new Exception("Unsafe replacement");}
        catch(InvalidDataException){}
        var profile=new Profile();
        profile.SetKey("Bearer test-value");
        if(profile.Key()!="test-value" || profile.secret=="test-value")throw new Exception("Credential check");
        profile.SetKey("");
        Microphone.Devices();
        using(var audio=new System.Media.SoundPlayer(typeof(VoiceKey).Assembly.GetManifestResourceStream("bubble.wav")))audio.Load();
        Console.WriteLine("OK: insertion, credentials, microphone enumeration and start sound");
        if(args.Length<2)return 0;
        if(args.Length>2 && args[2]=="http")
        {
            profile.protocol="http";profile.model="large-v3-turbo";
        }
        using var stop=new ManualResetEvent(false);
        using var limit=new CancellationTokenSource(50000);
        var wav=File.ReadAllBytes(args[1]);
        if(wav.Length<44 || BitConverter.ToInt32(wav,24)!=16000 || BitConverter.ToInt16(wav,22)!=1 ||
           BitConverter.ToInt16(wav,34)!=16 || BitConverter.ToInt32(wav,36)!=0x61746164)
            throw new InvalidDataException("Expected 16 kHz mono PCM WAV");
        string sent="";
        var turn=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued=args.Length>2 && args[2]=="queue";
        if(!queued)turn.SetResult(true);
        bool done=false;
        int chunks=0;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        long stopped=0;
        Speech.Run(profile,send=>{
            for(int i=44;i<wav.Length;i+=3200)
            {
                var part=new byte[Math.Min(3200,wav.Length-i)];
                Buffer.BlockCopy(wav,i,part,0,part.Length);
                if(!queued)Thread.Sleep(100);
                send(part);
            }
            stopped=clock.ElapsedMilliseconds;
            if(queued)turn.SetResult(true);
        },stop,(value,final,review)=>{
            if(!turn.Task.IsCompleted)throw new Exception("Result before previous job finished");
            if(final) {sent+=Speech.Unsent(sent,value);done=true;Console.WriteLine("After stop (ms): "+(clock.ElapsedMilliseconds-stopped));}
            else {sent+=value;chunks++;}
        },limit.Token,turn.Task).GetAwaiter().GetResult();
        Console.WriteLine("Updates: "+chunks+", final: "+done+", chars: "+sent.Length);
        if(!done || sent.Length==0 || (!queued && profile.protocol=="ws" && chunks<1))throw new Exception("Incomplete result");
        return 0;
    }
}
