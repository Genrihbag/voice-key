using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Hotkey : IDisposable
{
    delegate IntPtr Proc(int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int type,Proc proc,IntPtr module,uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr handle,int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr handle);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    readonly Proc callback;
    readonly IntPtr hook;
    readonly Control ui;
    readonly Action<bool> press;
    readonly Action cancel;
    public int Key;
    public bool Active, Down, Paused;
    bool escape;
#if NATIVE
    readonly HashSet<int> physicalKeys=new HashSet<int>();
    int pressedKey;
#endif

    public Hotkey(Control ui,int key,Action<bool> press,Action cancel):this(ui,key,press,cancel,true){}

    Hotkey(Control ui,int key,Action<bool> press,Action cancel,bool install)
    {
        this.ui=ui;Key=key;this.press=press;this.cancel=cancel;
        if(!install)return;
        callback=OnKey;
        hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
        if(hook==IntPtr.Zero) throw new Win32Exception();
    }

    IntPtr OnKey(int code,IntPtr message,IntPtr data)
    {
        if(code>=0 && (Marshal.ReadInt32(data,8)&0x10)==0 &&
           HandleKey(Marshal.ReadInt32(data),message.ToInt32()==0x100 || message.ToInt32()==0x104))
            return (IntPtr)1;
        return CallNextHookEx(hook,code,message,data);
    }

    bool HandleKey(int vk,bool down,int? modifiers=null)
    {
#if NATIVE
        bool fresh=down ? physicalKeys.Add(vk) : physicalKeys.Remove(vk);
        if(CaptureShortcut(vk,down))return true;
        bool trigger=Down && vk==pressedKey ||
            !Down && down && fresh && !Paused && Matches(Key,vk,modifiers??Modifiers());
        if(trigger)
#else
        if(vk==Key && (!Paused || Down))
#endif
        {
            if(Down!=down)
            {
                Down=down;
#if NATIVE
                if(down)pressedKey=vk;
#endif
                ui.BeginInvoke(new Action(()=>press(down)));
            }
            return true;
        }
        if(vk==27 && (Active || escape))
        {
            if(down && !escape) ui.BeginInvoke(cancel);
            escape=down;
            return true;
        }
        return false;
    }

    public void Dispose(){if(hook!=IntPtr.Zero)UnhookWindowsHookEx(hook);}
}

internal sealed class Destination
{
    [StructLayout(LayoutKind.Sequential)]
    struct Gui
    {
        public int size,flags;
        public IntPtr active,focus,capture,menu,move,caret;
        public int left,top,right,bottom;
    }
    // x64 INPUT union includes a MOUSEINPUT (32 bytes).
    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct Input
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort key;
        [FieldOffset(10)] public ushort scan;
        [FieldOffset(12)] public uint flags;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref Gui gui);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count,Input[] inputs,int size);
    readonly IntPtr window=GetForegroundWindow(),focus=Focused();
    readonly Task<string> original;
    Task<string> currentField;
    bool left;
    public Destination()
    {
        original=Task.Run(ReadField);
    }

    string ReadField()
    {
        try
        {
            if(!Matches())return null;
            var field=AutomationElement.FocusedElement;
            if(field==null || field.Current.IsPassword)return null;
            var type=field.Current.ControlType;
            if(type!=ControlType.Edit && !(type==ControlType.Document && field.Current.HasKeyboardFocus &&
                field.TryGetCurrentPattern(TextPattern.Pattern,out _)))return null;
            var id=field.GetRuntimeId();
            return Matches() && id!=null && id.Length>0?string.Join(".",id):null;
        }
        catch(Exception){return null;} // Some applications expose no accessibility provider.
    }
    public bool Here()
    {
        if(Matches())return true;
        left=true;
        currentField=null;
        return false;
    }
    public bool RequiresManual=>left && original.IsCompleted && original.Result==null;
    public async Task<bool> CanInsert()
    {
        if(!Here())return false;
        if(!original.IsCompleted || original.Result==null)return !left && original.IsCompleted;
        if(currentField!=null && !currentField.IsCompleted)return false;
        var check=currentField=Task.Run(ReadField);
        if(await Task.WhenAny(check,Task.Delay(1500))!=check || check!=currentField)return false;
        currentField=null;
        return original.Result==check.Result && Here();
    }
    static IntPtr Focused()
    {
        var g=new Gui {size=Marshal.SizeOf<Gui>()};
        return GetGUIThreadInfo(0,ref g)?g.focus:IntPtr.Zero;
    }

    public bool Matches()=>window!=IntPtr.Zero && window==GetForegroundWindow() && focus==Focused();

    static Input Key(ushort vk,bool up=false)=>new Input {type=1,key=vk,flags=up?2u:0u};
    static void Send(Input[] keys)
    {
        if(SendInput((uint)keys.Length,keys,40)!=keys.Length)
            throw new InvalidOperationException("Windows не разрешила вставку. Скопируй текст из трея.");
    }
    static void Type(string text)
    {
        var keys=new List<Input>(2*text.Length);
        foreach(char ch in text)
        {
            keys.Add(new Input {type=1,scan=ch,flags=4});
            keys.Add(new Input {type=1,scan=ch,flags=6});
        }
        Send(keys.ToArray());
    }

    public static bool ModifierHeld()=>new[]{16,17,18,91,92}.Any(k=>GetAsyncKeyState(k)<0);

    const string PrivateClipboard="ExcludeClipboardContentFromMonitorProcessing";
    internal static bool PlainText(string[] formats)=>formats.All(f=>f=="Text" || f=="UnicodeText" ||
        f=="OEMText" || f=="Locale" || f=="System.String" || f==PrivateClipboard);

    public static void CopyLocal(string text)
    {
        var data=new DataObject();
        data.SetText(text);
        data.SetData(PrivateClipboard,false,new System.IO.MemoryStream(new byte[4]));
        Clipboard.SetDataObject(data,true);
    }

    internal static bool Separate(char before,char after)
    {
        return (char.IsLetterOrDigit(before) || ".,!?…:;)]}»”%".IndexOf(before)>=0) &&
               (char.IsLetterOrDigit(after) || "([{«„".IndexOf(after)>=0);
    }

    bool CheckBoundary(char first)
    {
        try
        {
            var field=AutomationElement.FocusedElement;
            if(field==null || field.Current.IsPassword ||
               !field.TryGetCurrentPattern(TextPattern.Pattern,out var pattern))return false;
            var selection=((TextPattern)pattern).GetSelection();
            if(selection.Length!=1)return false;
            var caret=selection[0];
            var start=TextPatternRangeEndpoint.Start;
            if(caret.CompareEndpoints(start,caret,TextPatternRangeEndpoint.End)!=0 ||
               caret.MoveEndpointByUnit(start,TextUnit.Character,-1)!=-1)return false;
            var ch=caret.GetText(1);
            return ch.Length==1 && Separate(ch[0],first);
        }
        catch(Exception){return false;}
    }

    public async Task<bool> NeedsSpace(string text)
    {
        if(string.IsNullOrEmpty(text) || !Matches())return false;
        var check=Task.Run(()=>CheckBoundary(text[0]));
        return await Task.WhenAny(check,Task.Delay(150))==check && check.Result && Matches();
    }

    public async Task Insert(string text,string output)
    {
        if(text.Length==0)return;
        if(!Matches()) throw new InvalidOperationException("Сменилось окно. Последний текст доступен в трее.");
        if(ModifierHeld())
            throw new InvalidOperationException("Зажата служебная клавиша. Скопируй текст из трея.");
        text=text.Replace("\r"," ").Replace("\n"," ").Replace("\0","");
        if(output=="type"){Type(text);return;}
        var original=Clipboard.GetDataObject();
        string[] formats=original?.GetFormats(false)??new string[0];
        // Do not replace images, files, rich text or delayed clipboard data.
        if(!PlainText(formats))
        {Type(text);return;}
        string old=Clipboard.ContainsText()?Clipboard.GetText():null;
        if(formats.Length>0 && old==null){Type(text);return;}
        CopyLocal(text);
        var seq=GetClipboardSequenceNumber();
        try
        {
            if(!Matches()) throw new InvalidOperationException("Сменилось окно. Текст доступен в трее.");
            ushort mod=(ushort)(output=="shift"?16:17), key=(ushort)(output=="shift"?45:86);
            Send(new[]{Key(mod),Key(key),Key(key,true),Key(mod,true)});
            await Task.Delay(450);
        }
        finally
        {
            if(seq==GetClipboardSequenceNumber())
            {
                if(string.IsNullOrEmpty(old)) Clipboard.Clear();
                else CopyLocal(old);
            }
        }
    }
}
