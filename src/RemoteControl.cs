using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace PhoneAudioTray
{
    internal sealed class ControlAction
    {
        internal string Name;
        internal DesktopInput.Input[] Inputs;
        internal bool Lock;
    }
    internal sealed class RemoteControl
    {
        private readonly Action<ControlAction> perform;
        internal RemoteControl() : this(DesktopInput.Execute) { }
        internal RemoteControl(Action<ControlAction> perform) { this.perform = perform; }
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private int moves, actions;
        private readonly HashSet<string> ids = new HashSet<string>();
        private readonly Queue<string> order = new Queue<string>();
        private static readonly Dictionary<string, ushort[]> Keys = new Dictionary<string, ushort[]> {
            {"copy",new ushort[]{0x11,0x43}}, {"paste",new ushort[]{0x11,0x56}}, {"cut",new ushort[]{0x11,0x58}},
            {"undo",new ushort[]{0x11,0x5a}}, {"selectAll",new ushort[]{0x11,0x41}}, {"switchWindow",new ushort[]{0x12,0x09}},
            {"enter",new ushort[]{0x0d}}, {"backspace",new ushort[]{0x08}}, {"escape",new ushort[]{0x1b}}
        };
        private static readonly Dictionary<string, ushort> Media = new Dictionary<string, ushort> {
            {"playPause",0xb3}, {"previous",0xb1}, {"next",0xb0}, {"volumeUp",0xaf}, {"volumeDown",0xae}, {"mute",0xad}
        };
        internal static int Number(IDictionary<string, object> message, string key, int min, int max)
        {
            object value;
            if (!message.TryGetValue(key,out value) || !(value is int) || (int)value < min || (int)value > max) throw new InvalidDataException("Invalid numeric control parameter");
            return (int)value;
        }
        private static void Shortcut(List<DesktopInput.Input> inputs, string name)
        {
            ushort[] keys;
            if (!Keys.TryGetValue(name,out keys)) throw new InvalidDataException("Shortcut not allowed");
            foreach (var key in keys) inputs.Add(DesktopInput.Key(key,false));
            foreach (var key in keys.Reverse()) inputs.Add(DesktopInput.Key(key,true));
        }
        internal static ControlAction Prepare(IDictionary<string, object> message, bool allowLock)
        {
            string action=UsbProtocol.Text(message,"action",32); var inputs=new List<DesktopInput.Input>();
            switch(action) {
                case "move": inputs.Add(DesktopInput.Mouse(Number(message,"dx",-200,200),Number(message,"dy",-200,200),0,1)); break;
                case "scroll": inputs.Add(DesktopInput.Mouse(0,0,unchecked((uint)(Number(message,"delta",-10,10)*120)),0x800)); break;
                case "click":
                    string button=UsbProtocol.Text(message,"button",10);
                    if (button!="left" && button!="right") throw new InvalidDataException("Button not allowed");
                    inputs.Add(DesktopInput.Mouse(0,0,0,button=="left"?2u:8u)); inputs.Add(DesktopInput.Mouse(0,0,0,button=="left"?4u:16u)); break;
                case "text":
                    string text=UsbProtocol.Text(message,"text",2000);
                    if (text.Length==0 || text.Any(char.IsControl)) throw new InvalidDataException("Text contains control characters");
                    for(int i=0;i<text.Length;i++) {
                        if (char.IsHighSurrogate(text[i])) { if(i+1>=text.Length || !char.IsLowSurrogate(text[i+1])) throw new InvalidDataException("Invalid Unicode"); }
                        else if(char.IsLowSurrogate(text[i]) && (i==0 || !char.IsHighSurrogate(text[i-1]))) throw new InvalidDataException("Invalid Unicode");
                        inputs.Add(DesktopInput.Unicode(text[i],false)); inputs.Add(DesktopInput.Unicode(text[i],true));
                    }
                    break;
                case "key": Shortcut(inputs,UsbProtocol.Text(message,"name",32)); break;
                case "media":
                    ushort media; if(!Media.TryGetValue(UsbProtocol.Text(message,"name",32),out media)) throw new InvalidDataException("Media key not allowed");
                    inputs.Add(DesktopInput.Key(media,false)); inputs.Add(DesktopInput.Key(media,true)); break;
                case "macro":
                    object raw; if(!message.TryGetValue("keys",out raw) || !(raw is IList)) throw new InvalidDataException("Invalid macro");
                    var steps=(IList)raw; if(steps.Count<1 || steps.Count>8) throw new InvalidDataException("Macro exceeds limit");
                    foreach(var step in steps) { if(!(step is string)) throw new InvalidDataException("Invalid macro step"); Shortcut(inputs,(string)step); }
                    break;
                case "lock": if(!allowLock) throw new InvalidOperationException("电脑尚未允许锁屏"); break;
                default: throw new InvalidDataException("Control action not allowed");
            }
            return new ControlAction { Name=action, Lock=action=="lock", Inputs=inputs.ToArray() };
        }
        internal void Execute(IDictionary<string, object> message, bool allowLock)
        {
            var action=Prepare(message,allowLock);
            string id=UsbProtocol.Text(message,"id",64);
            if(id.Length==0 || ids.Contains(id)) throw new InvalidDataException("Duplicate control request");
            if(clock.ElapsedMilliseconds>=1000) { moves=actions=0; clock.Restart(); }
            if(action.Name=="move") { if(++moves>120) throw new InvalidOperationException("操作过于频繁"); }
            else if(++actions>30) throw new InvalidOperationException("操作过于频繁");
            ids.Add(id); order.Enqueue(id); if(order.Count>512) ids.Remove(order.Dequeue());
            perform(action);
        }
    }
    internal static class DesktopInput
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Keyboard { internal ushort Key, Scan; internal uint Flags, Time; internal UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] internal struct MouseData { internal int X,Y; internal uint Data,Flags,Time; internal UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)] internal struct Data { [FieldOffset(0)] internal Keyboard Keyboard; [FieldOffset(0)] internal MouseData Mouse; }
        [StructLayout(LayoutKind.Sequential)] internal struct Input { internal uint Type; internal Data Data; }
        [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count,Input[] inputs,int size);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder info,uint length,out uint needed);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern bool LockWorkStation();
        internal static Input Key(ushort key,bool up) { return new Input { Type=1,Data=new Data { Keyboard=new Keyboard { Key=key,Flags=up?2u:0u } } }; }
        internal static Input Unicode(char c,bool up) { return new Input { Type=1,Data=new Data { Keyboard=new Keyboard { Scan=c,Flags=4u|(up?2u:0u) } } }; }
        internal static Input Mouse(int x,int y,uint data,uint flags) { return new Input { Data=new Data { Mouse=new MouseData { X=x,Y=y,Data=data,Flags=flags } } }; }
        internal static bool Interactive()
        {
            var desktop=OpenInputDesktop(0,false,1);
            if(desktop==IntPtr.Zero) return false;
            try { uint needed; var name=new StringBuilder(256); return GetUserObjectInformation(desktop,2,name,512,out needed) && name.ToString()=="Default" && NativeWin.GetForegroundWindow()!=IntPtr.Zero; }
            finally { CloseDesktop(desktop); }
        }
        internal static void Execute(ControlAction action)
        {
            if(!Interactive()) throw new InvalidOperationException("电脑锁屏或安全桌面无法接收控制");
            if(action.Lock) { if(!LockWorkStation()) throw new InvalidOperationException("Windows 未接受锁屏请求"); return; }
            if(action.Name!="move") {
                var keys = new HashSet<int>(new[] {0x10,0x11,0x12,0x5b,0x5c,0x01,0x02});
                foreach(var item in action.Inputs) if(item.Type==1 && item.Data.Keyboard.Key!=0) keys.Add(item.Data.Keyboard.Key);
                foreach(var key in keys) if((GetAsyncKeyState(key)&0x8000)!=0) throw new InvalidOperationException("请先松开电脑上正在按住的按键或鼠标按钮");
            }
            int size=Marshal.SizeOf(typeof(Input)); uint sent=SendInput((uint)action.Inputs.Length,action.Inputs,size);
            if(sent==action.Inputs.Length) return;
            // Partial injection must not leave a modifier or button held down.
            var releases=new List<Input>();
            for(int i=0;i<sent;i++) {
                var input=action.Inputs[i];
                if(input.Type==1 && (input.Data.Keyboard.Flags&2)==0) { input.Data.Keyboard.Flags|=2; releases.Add(input); }
                if(input.Type==0 && (input.Data.Mouse.Flags&2)!=0) releases.Add(Mouse(0,0,0,4));
                if(input.Type==0 && (input.Data.Mouse.Flags&8)!=0) releases.Add(Mouse(0,0,0,16));
            }
            if(releases.Count>0) SendInput((uint)releases.Count,releases.ToArray(),size);
            throw new InvalidOperationException("Windows 未完整接受输入（可能是管理员窗口），请核对后重试");
        }
    }
}
