using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PhoneAudioTray
{
    // Explicit opt-in only. Sends synthetic input exclusively while this test owns foreground.
    // No clipboard, media, window switching, lock, or personal application interaction.
    internal static class RemoteControlDeviceCheck
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length != 1 || args[0] != "--execute-synthetic-input") return 2;
            Application.EnableVisualStyles();
            int result = 1, checks = 0;
            var originalCursor = Cursor.Position;
            using (var form = new Form { Text = "传声 · 合成输入验收", Width = 650, Height = 300, StartPosition = FormStartPosition.CenterScreen })
            using (var text = new TextBox { Multiline = true, Dock = DockStyle.Top, Height = 140 })
            using (var button = new Button { Text = "合成点击目标", Width = 200, Height = 50, Top = 160, Left = 20 }) {
                form.Controls.Add(text); form.Controls.Add(button);
                int clicks = 0, wheel = 0;
                button.Click += (s,e) => clicks++;
                text.MouseWheel += (s,e) => wheel += e.Delta;
                var control = new RemoteControl();
                Action<string,string,object> send = (action,key,value) => {
                    if (NativeWin.GetForegroundWindow() != form.Handle) throw new Exception("Test window lost foreground; no input sent");
                    var frame = UsbProtocol.Message("control"); frame["id"] = Guid.NewGuid().ToString("N"); frame["action"] = action; frame[key] = value;
                    control.Execute(frame,false);
                };
                Action<bool,string> check = (ok,name) => { if (!ok) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); };
                form.Shown += async (s,e) => {
                    try {
                        form.Activate(); text.Focus();
                        Console.WriteLine("Waiting up to 60 seconds for test window foreground; release keyboard and mouse.");
                        for (int i = 0; i < 600 && NativeWin.GetForegroundWindow() != form.Handle; i++) await Task.Delay(100);
                        text.Focus(); await Task.Delay(500);
                        send("text","text","Transmit 合成测试 日本語 😀"); await Task.Delay(200);
                        check(text.Text == "Transmit 合成测试 日本語 😀", "Unicode input received by owned test window");
                        send("key","name","selectAll"); await Task.Delay(100);
                        send("text","text","replace"); await Task.Delay(150);
                        check(text.Text == "replace", "balanced Ctrl+A and replacement");
                        send("key","name","backspace"); await Task.Delay(100);
                        check(text.Text == "replac", "backspace received");
                        Cursor.Position = text.PointToScreen(new Point(40,40));
                        send("scroll","delta",1); await Task.Delay(100);
                        check(wheel == 120, "mouse wheel delivered to owned control");
                        var target = button.PointToScreen(new Point(button.Width/2,button.Height/2));
                        Cursor.Position = target;
                        if (!button.ClientRectangle.Contains(button.PointToClient(Cursor.Position))) throw new Exception("Cursor outside synthetic click target");
                        send("click","button","left"); await Task.Delay(150);
                        check(clicks == 1, "balanced left click received by owned button");
                        result = 0;
                        Console.WriteLine("PASS RemoteControlDeviceCheck " + checks + " real Windows input checks; no phone transport or media/lock test");
                    } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
                    finally { Cursor.Position = originalCursor; form.Close(); }
                };
                Application.Run(form);
            }
            return result;
        }
    }
}
