using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class Hotkey
{
    const int Ctrl=256,Shift=512,Alt=1024,Win=2048;
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    static int Flag(int k)=>k==162||k==163?Ctrl:k==160||k==161?Shift:k==164||k==165?Alt:k==91||k==92?Win:0;
    static int Modifiers()
    {
        int mods=0;
        if(GetAsyncKeyState(17)<0)mods|=Ctrl;
        if(GetAsyncKeyState(16)<0)mods|=Shift;
        if(GetAsyncKeyState(18)<0)mods|=Alt;
        if(GetAsyncKeyState(91)<0 || GetAsyncKeyState(92)<0)mods|=Win;
        return mods;
    }

    internal static bool Matches(int key,int vk,int held)=>(key&255)==vk && (key&~255)==(held&~Flag(vk));
    internal static bool Valid(int key)=>key>0 && key<4096 && (key&255)>=8 && (key&255)<255 && (key&255)!=231;
    public static string Describe(int key)
    {
        var names=new List<string>();
        if((key&Ctrl)!=0)names.Add("Ctrl");
        if((key&Shift)!=0)names.Add("Shift");
        if((key&Alt)!=0)names.Add("Alt");
        if((key&Win)!=0)names.Add("Win");
        int vk=key&255;
        names.Add(vk switch {
            160=>"Левый Shift",161=>"Правый Shift",162=>"Левый Ctrl",163=>"Правый Ctrl",
            164=>"Левый Alt",165=>"Правый Alt",91=>"Левый Win",92=>"Правый Win",
            32=>"Пробел",13=>"Enter",27=>"Esc",_=>new KeysConverter().ConvertToString((Keys)vk)
        });
        return string.Join(" + ",names);
    }

    readonly HashSet<int> heldKeys=new HashSet<int>();
    Action<int> capture;
    int candidate;
    int captureVersion;
    internal static void CheckShortcut(Action<int> assign,Func<int> saved)
    {
        using var control=new Control();
        control.CreateControl();
        var actions=new List<bool>();
        using var test=new Hotkey(control,saved(),actions.Add,()=>{},false);
        test.capture=value=>{assign(value);test.Key=saved();};
        const int v=(int)Keys.V;
        if(!test.HandleKey(v,true,0) || !test.HandleKey(v,false,0))throw new Exception("V capture failed");
        Application.DoEvents();
        if(actions.Count!=0 || test.Key!=v || test.HandleKey(v,true,Ctrl) || test.HandleKey(v,false,Ctrl))
            throw new Exception("Capture started dictation or intercepted Ctrl+V");
        test.HandleKey(v,true,0);
        test.HandleKey(v,true,0);
        test.HandleKey(v,false,0);
        Application.DoEvents();
        if(actions.Count!=2 || !actions[0] || actions[1] || test.Down)throw new Exception("V press/release failed");
    }
    public bool Listen(Action<int> finished)
    {
        if(finished!=null && (Active || Down || heldKeys.Count!=0 || physicalKeys.Count!=0 || Modifiers()!=0))return false;
        candidate=0;capture=finished;captureVersion++;return true;
    }
    bool CaptureShortcut(int vk,bool down)
    {
        if(capture==null && !heldKeys.Contains(vk))return false;
        if(down)
        {
            if(!heldKeys.Add(vk))return true;
            if(Valid(vk) && capture!=null && (candidate==0 || Flag(candidate&255)!=0))
            {
                int mods=0;
                foreach(int key in heldKeys)if(key!=vk)mods|=Flag(key);
                candidate=(mods&~Flag(vk))|vk;
            }
        }
        else
        {
            if(!heldKeys.Remove(vk))return false;
            if(heldKeys.Count==0 && capture!=null && candidate!=0)
            {
                var done=capture;
                int value=candidate;
                int version=captureVersion;
                capture=null;
                ui.BeginInvoke(new Action(()=>{if(version==captureVersion)done(value);}));
            }
        }
        return true;
    }
}
