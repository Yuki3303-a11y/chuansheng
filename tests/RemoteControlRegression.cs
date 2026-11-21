using System;
using System.Collections.Generic;
using System.Linq;
namespace PhoneAudioTray {
    internal static class RemoteControlRegression {
        private static int checks;
        private static void Check(bool ok,string name) { if(!ok) throw new Exception(name); checks++; }
        private static void Reject(Action action,string name) { try { action(); } catch { checks++; return; } throw new Exception("Accepted "+name); }
        private static Dictionary<string,object> Message(string action) { return new Dictionary<string,object>{{"type","control"},{"action",action},{"id",Guid.NewGuid().ToString("N")}}; }
        public static int Main() {
            try {
                Reject(()=>RemoteControl.Prepare(Message("shell"),true),"arbitrary commands");
                Reject(()=>RemoteControl.Prepare(Message("lock"),false),"lock without separate permission");
                Check(RemoteControl.Prepare(Message("lock"),true).Lock,"explicit allowed lock");
                var key=Message("key"); key["name"]="copy";
                var prepared=RemoteControl.Prepare(key,false);
                Check(prepared.Inputs.Length==4 && prepared.Inputs[0].Data.Keyboard.Key==0x11 && prepared.Inputs[3].Data.Keyboard.Flags==2,"Ctrl+C balanced key sequence");
                key["name"]="execute"; Reject(()=>RemoteControl.Prepare(key,false),"unlisted shortcut");
                var text=Message("text"); text["text"]="中文😀";
                var typed=RemoteControl.Prepare(text,false);
                Check(typed.Inputs.Length==8 && typed.Inputs.All(x=>x.Type==1 && x.Data.Keyboard.Key==0 && (x.Data.Keyboard.Flags&4)!=0),"Unicode packets preserve surrogate pairs without clipboard");
                foreach(var invalid in new[]{"run\r\n","tab\t","\0",new string('x',2001),"\ud800"}) { text["text"]=invalid; Reject(()=>RemoteControl.Prepare(text,false),"control characters/oversize/broken Unicode"); }
                var move=Message("move"); move["dx"]=-200; move["dy"]=200;
                Check(RemoteControl.Prepare(move,false).Inputs[0].Data.Mouse.X==-200,"bounded relative movement");
                move["dx"]=201; Reject(()=>RemoteControl.Prepare(move,false),"large movement");
                move["dx"]=1.1; Reject(()=>RemoteControl.Prepare(move,false),"fractional movement");
                var click=Message("click"); click["button"]="left";
                Check(RemoteControl.Prepare(click,false).Inputs.Select(x=>x.Data.Mouse.Flags).SequenceEqual(new uint[]{2,4}),"balanced click");
                click["button"]="middle-command"; Reject(()=>RemoteControl.Prepare(click,false),"invalid mouse button");
                var scroll=Message("scroll"); scroll["delta"]=-2;
                Check(unchecked((int)RemoteControl.Prepare(scroll,false).Inputs[0].Data.Mouse.Data)==-240,"signed wheel delta");
                var macro=Message("macro"); macro["keys"]=new object[]{"selectAll","copy"};
                Check(RemoteControl.Prepare(macro,false).Inputs.Length==8,"finite macro expands only allowed keys");
                macro["keys"]=new object[]{"copy","shell"}; Reject(()=>RemoteControl.Prepare(macro,false),"command in macro");
                macro["keys"]=Enumerable.Repeat((object)"copy",9).ToArray(); Reject(()=>RemoteControl.Prepare(macro,false),"oversize macro");
                var media=Message("media"); media["name"]="mute";
                Check(RemoteControl.Prepare(media,false).Inputs[0].Data.Keyboard.Key==0xad,"native Windows mute key");
                int performed=0; var controller=new RemoteControl(action=>performed++);
                controller.Execute(media,false); Reject(()=>controller.Execute(media,false),"duplicate operation ID");
                Check(performed==1,"duplicate never reaches input sink");
                controller=new RemoteControl(action=>performed++); move["dx"]=1;
                for(int i=0;i<120;i++) { move["id"]=i.ToString(); controller.Execute(move,false); }
                move["id"]="overflow"; Reject(()=>controller.Execute(move,false),"movement flood");
                Console.WriteLine("PASS RemoteControlRegression "+checks+" checks; no actual desktop input"); return 0;
            } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
