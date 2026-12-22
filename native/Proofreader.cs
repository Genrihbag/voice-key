using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

internal static class Proofreader
{
    static readonly Dictionary<string,string> Spelling=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
        {"зделать","сделать"},{"зделал","сделал"},{"зделай","сделай"},{"пожалуста","пожалуйста"},
        {"пожалуйсто","пожалуйста"},{"спосибо","спасибо"},{"здраствуйте","здравствуйте"},
        {"извените","извините"},{"севодня","сегодня"},{"сдесь","здесь"},
        {"вообщем","в общем"},{"вобщем","в общем"},{"будующий","будущий"},
        {"придти","прийти"},{"учавствовать","участвовать"},{"чувсвую","чувствую"}
    };

    static string Capital(string word)=>char.ToUpperInvariant(word[0])+word.Substring(1);

    public sealed class Stream
    {
        readonly StringBuilder raw=new StringBuilder();
        string sent="";

        public string Push(string value,bool final)
        {
            if(final)return Clean(value,true);
            raw.Append(value);
            int end=raw.Length;
            while(end>0 && !char.IsWhiteSpace(raw[end-1]))end--;
            if(end==0)return "";
            var clean=Clean(raw.ToString(0,end),false);
            // Punctuation after the last word can still change with the next fragment.
            int stable=clean.Length;
            while(stable>0 && !char.IsLetterOrDigit(clean[stable-1]))stable--;
            if(stable<=sent.Length || !clean.StartsWith(sent,StringComparison.Ordinal))return "";
            var delta=clean.Substring(sent.Length,stable-sent.Length);
            sent=clean.Substring(0,stable);
            return delta;
        }
    }

    static string Clean(string text,bool final)
    {
        if(string.IsNullOrWhiteSpace(text))return text;
        int end=text.TrimEnd().Length;
        // Skip code, domains, mixed-language identifiers and file paths.
        return Regex.Replace(text,@"`[^`]*`?|(?<!\S)(?:(?!\S*[а-яА-ЯёЁ]\.[а-яА-ЯёЁ])[А-Яа-яЁё«»(),;:!?….]+(?=\s|$) *)+",run=>{
            var s=run.Value;
            if(s[0]=='`' || !Regex.IsMatch(s,@"[А-Яа-яЁё]"))return s;
            s=Regex.Replace(s,@"(?:\.{3,}|…)+",m=>
                m.Index>0 && m.Index+m.Length<s.Length && s[m.Index+m.Length]!=' ' ? " " : "");
            if(run.Index+run.Length>=end || text[run.Index+run.Length]=='\r' || text[run.Index+run.Length]=='\n')
                s=s.TrimEnd(' ');
            s=s.TrimStart(' ');
            s=Regex.Replace(s,@"(?<=\S) +(?=[,;:!?.…])","");
            s=Regex.Replace(s,@"(?<=\S) {2,}(?=\S)"," ");
            s=Regex.Replace(s,@"([,;:!?])(?=[А-Яа-яЁё])","$1 ");
            s=Regex.Replace(s,@"[А-Яа-яЁё]+",m=>{
                var word=m.Value;
                if(!Spelling.TryGetValue(word,out var replacement))return word;
                if(word==word.ToUpperInvariant())return replacement.ToUpperInvariant();
                if(word.Substring(1)!=word.Substring(1).ToLowerInvariant())return word;
                return char.IsUpper(word[0]) ? Capital(replacement) : replacement;
            });
            s=Regex.Replace(s,@"\b(думаю|знаю|уверен|уверена|считаю|надеюсь) (?=что\b)","$1, ",RegexOptions.IgnoreCase);
            int start=run.Index;
            while(start>0 && (text[start-1]==' ' || text[start-1]=='\t'))start--;
            if(start==0 || "\r\n!?".IndexOf(text[start-1])>=0)
                s=Regex.Replace(s,@"\A([«(]?)([а-яё]+)\b",m=>m.Groups[1].Value+Capital(m.Groups[2].Value));
            s=Regex.Replace(s,@"(?<=[!?] |[а-яё]{3}\. )[а-яё]+\b",m=>Capital(m.Value));
            if(final && run.Index+run.Length>=end && !s.EndsWith(", что",StringComparison.OrdinalIgnoreCase))
                s=Regex.Replace(s,@"(?<=[а-яё]{2})\z",".");
            return s;
        });
    }

    public static void Check()
    {
        const string tech="OpenRouter C++ .NET 4.8 12:30 3,14 https://пример.рф/зделать?q=1,2 test@example.org";
        const string speech="я думаю... что это… надо ... зделать...";
        const string expected="Я думаю, что это надо сделать.";
        for(int split=0;split<=speech.Length;split++)
        {
            var live=new Stream();
            var prefix=live.Push(speech.Substring(0,split),false);
            if(!expected.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidOperationException("Live prefix");
            prefix+=live.Push(speech.Substring(split),false);
            if(prefix!="Я думаю, что это надо" || live.Push(speech,true)!=expected)
                throw new InvalidOperationException("Live continuation");
        }
        if(Clean(tech,true)!=tech || Clean("  \r\n\t",true)!="  \r\n\t" ||
            Clean("я думаю... что",true)!="Я думаю, что" ||
            Clean("`я думаю... что` https://example.org/...",true)!="`я думаю... что` https://example.org/..." ||
            Clean("спосибо  ,мир! да да да",true)!="Спасибо, мир! Да да да." ||
            Clean("извените\r\n\r\nя думаю что это надо зделать",true)!="Извините\r\n\r\nЯ думаю, что это надо сделать." ||
            Clean("ЗДЕЛАЙ! зДелай?",true)!="СДЕЛАЙ! зДелай?" ||
            Clean("сдесь пример.рф зделай",true)!="Здесь пример.рф сделай.")
            throw new InvalidOperationException("Local proofreader");
    }
}
