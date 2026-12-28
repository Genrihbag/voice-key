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

        public string Push(string value,bool final,bool completeWords=false)
        {
            if(final)return Clean(value,true);
            raw.Append(value);
            int end=raw.Length;
            if(!completeWords)while(end>0 && !char.IsWhiteSpace(raw[end-1]))end--;
            if(end==0)return "";
            var complete=raw.ToString(0,end);
            // The comma before «скорее всего» depends on the second word.
            var pending=Regex.Match(complete,@"\bскорее\s*$",RegexOptions.IgnoreCase);
            if(pending.Success)complete=complete.Substring(0,pending.Index);
            var clean=Clean(complete,false);
            // Punctuation after the last word can still change with the next fragment.
            int stable=clean.Length;
            while(stable>0 && !char.IsLetterOrDigit(clean[stable-1]))stable--;
            if(stable<=sent.Length || !clean.StartsWith(sent,StringComparison.Ordinal))return "";
            var delta=clean.Substring(sent.Length,stable-sent.Length);
            sent=clean.Substring(0,stable);
            return delta;
        }
    }

    public static string FormatFile(string text)=>Clean(text,true,false);

    static string Clean(string text,bool final,bool spelling=true)
    {
        if(string.IsNullOrWhiteSpace(text))return text;
        int end=text.TrimEnd().Length;
        // Skip code, domains, mixed-language identifiers and file paths.
        return Regex.Replace(text,@"`[^`]*`?|(?<!\S)(?:(?!\S*[а-яА-ЯёЁ]\.[а-яА-ЯёЁ])[А-Яа-яЁё«»(),;:!?….]+(?=\s|$) *)+",run=>{
            var s=run.Value;
            if(s[0]=='`' || !Regex.IsMatch(s,@"[А-Яа-яЁё]"))return s;
            if(spelling)s=Regex.Replace(s,@"(?:\.{3,}|…)+",m=>
                m.Index>0 && m.Index+m.Length<s.Length && s[m.Index+m.Length]!=' ' ? " " : "");
            if(run.Index+run.Length>=end || text[run.Index+run.Length]=='\r' || text[run.Index+run.Length]=='\n')
                s=s.TrimEnd(' ');
            s=s.TrimStart(' ');
            s=Regex.Replace(s,@"(?<=\S) +(?=[,;:!?.…])","");
            s=Regex.Replace(s,@"(?<=\S) {2,}(?=\S)"," ");
            s=Regex.Replace(s,@"([,;:!?])(?=[А-Яа-яЁё])","$1 ");
            if(spelling)s=Regex.Replace(s,@"[А-Яа-яЁё]+",m=>{
                var word=m.Value;
                if(!Spelling.TryGetValue(word,out var replacement))return word;
                if(word==word.ToUpperInvariant())return replacement.ToUpperInvariant();
                if(word.Substring(1)!=word.Substring(1).ToLowerInvariant())return word;
                return char.IsUpper(word[0]) ? Capital(replacement) : replacement;
            });
            s=Regex.Replace(s,@"\b(думаю|знаю|уверен|уверена|считаю|надеюсь) (?=что\b)","$1, ",RegexOptions.IgnoreCase);
            s=Regex.Replace(s,@"\b(всё|все|то) (?=что\b)","$1, ",RegexOptions.IgnoreCase);
            s=Regex.Replace(s,@"(?<=[а-яё]) (?=а [а-яё])",", ");
            s=Regex.Replace(s,@"(?<=[а-яё]) (?=скорее всего\b)",", ",RegexOptions.IgnoreCase);
            s=Regex.Replace(s,@"\b(скорее всего) (?=[а-яё])","$1, ",RegexOptions.IgnoreCase);
            s=Regex.Replace(s,@"(?<=[а-яё]) (А(?= [а-яё])|Но|Поэтому|Зато|Однако|Чтобы|Потому что|Хотя)\b",
                m=>", "+m.Groups[1].Value.ToLowerInvariant());
            s=Regex.Replace(s,@"(?<=,) (А|Но|Поэтому|Зато|Однако|Чтобы|Потому что|Хотя)\b",
                m=>" "+m.Groups[1].Value.ToLowerInvariant());
            s=Regex.Replace(s,@"(?<=[а-яё,]) (И|Или)\b",m=>" "+m.Groups[1].Value.ToLowerInvariant());
            s=Regex.Replace(s,@"(?<=[а-яё]) (поэтому|зато|однако|потому что)\b",", $1");
            // A capitalized particle or pronoun can start a new clause, unlike a proper name.
            if(!spelling)s=Regex.Replace(s,@"(?<=[а-яё]) (?=(?:Не|Это|Мы|Вы|Ты|Он|Она|Они|Я|Просто|Уже|Сейчас|Потом|Затем|Тогда|Ведь|Здесь|Там) [а-яё])",". ");
            int start=run.Index;
            while(start>0 && (text[start-1]==' ' || text[start-1]=='\t'))start--;
            if(start==0 || "\r\n!?".IndexOf(text[start-1])>=0)
                s=Regex.Replace(s,@"\A([«(]?)([а-яё]+)\b",m=>m.Groups[1].Value+Capital(m.Groups[2].Value));
            s=Regex.Replace(s,@"(?<=[!?…] |[а-яё]{2}\. )[а-яё]+\b",m=>Capital(m.Value));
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
        const string example="заказ готов Поэтому курьер скорее всего приедет И привезёт его";
        const string formatted="Заказ готов, поэтому курьер, скорее всего, приедет и привезёт его.";
        if(FormatFile(example)!=formatted ||
           FormatFile("всё что мы проверили, готово а остальное скорее всего завтра")!="Всё, что мы проверили, готово, а остальное, скорее всего, завтра." ||
           FormatFile("встречи не будет Не волнуйся Просто открой календарь И выбери день")!="Встречи не будет. Не волнуйся. Просто открой календарь и выбери день." ||
           FormatFile("Вот класс А. Иван Петров проверил API v2.1")!="Вот класс А. Иван Петров проверил API v2.1" ||
           FormatFile("зделай это")!="Зделай это.")throw new InvalidOperationException("File punctuation");
        var stream=new Stream();
        string inserted="";
        foreach(char c in example)
        {
            inserted+=stream.Push(c.ToString(),false);
            if(!formatted.StartsWith(inserted,StringComparison.Ordinal))throw new InvalidOperationException("Live punctuation");
        }
        if(stream.Push(example,true)!=formatted || Clean("Анна и Иван уже здесь. мы ждём",true)!="Анна и Иван уже здесь. Мы ждём." ||
            Clean("Скорее всего, да.",true)!="Скорее всего, да.")throw new InvalidOperationException("Final punctuation");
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
