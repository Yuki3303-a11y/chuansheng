using System;
using System.Reflection;
using System.Diagnostics;
using System.Threading;

namespace PhoneAudioTray
{
    internal static class ScreenPowerRegression
    {
        private static int checks;
        private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; }
        public static int Main(string[] commandLine)
        {
            if (commandLine.Length > 0) { Thread.Sleep(30000); return 0; }
            try {
                var type = typeof(Program).Assembly.GetType("PhoneAudioTray.ScreenPower");
                Check(type != null, "screen power implementation missing");
                var args = type.GetMethod("LaunchArguments", BindingFlags.Static | BindingFlags.NonPublic);
                Check((string)args.Invoke(null, new object[] { false, true }) == "", "audio must not change screen or sleep settings");
                var normal = (string)args.Invoke(null, new object[] { true, false });
                Check(!normal.Contains("--turn-screen-off") && normal.Contains("--stay-awake") && normal.Contains("--shortcut-mod=lalt,lsuper"), "video stays awake with stock shortcuts but screen-off remains opt-in");
                var enabled = (string)args.Invoke(null, new object[] { true, true });
                Check(enabled.Contains("--turn-screen-off") && enabled.Contains("--stay-awake"), "video opt-in must use native scrcpy lifecycle");
                Check(!enabled.Contains("power-off-on-close"), "exit must restore display");
                var set = typeof(Program).GetMethod("SetScreenOff");
                Check(((string)set.Invoke(null, new object[] { true })).StartsWith("OK"), "idle opt-in accepted");
                Check(Program.Sessions.Count == 0, "setting cannot start a session");
                var response = (string)type.GetMethod("Request", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { new Session { IsMic = true }, true });
                Check(response.StartsWith("ERR"), "microphone session cannot receive display controls");
                set.Invoke(null, new object[] { false });
                Check(Commands.Execute("screen-off invalid").StartsWith("ERR"), "invalid command rejected");
                Program.Sessions.Add(new Session { IsVideo = true, Serial = "first" });
                Program.Sessions.Add(new Session { IsVideo = true, Serial = "second" });
                Check(Program.SetScreenOff(true).Contains("多路画面"), "multiple video sessions must reject before any input injection");
                Check(!Program.ScreenOff && Program.Sessions.Count == 2, "multi-session rejection preserves preference and sessions");
                Program.Sessions.Clear();
                using (var child = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "fake-scrcpy") { UseShellExecute = false, CreateNoWindow = true })) {
                    var session = new Session { Proc = child, Serial = "synthetic", IsVideo = true };
                    Program.Sessions.Add(session);
                    try {
                        var pid = child.Id;
                        Check(Program.SetScreenOff(true).StartsWith("ERR"), "missing video window must fail without injecting keys");
                        Check(!Program.ScreenOff, "failed request must preserve previous preference");
                        Check(!child.HasExited && session.Proc.Id == pid && Program.Sessions.Count == 1, "toggle must not restart sound/video process");
                        using (var observer = Process.GetProcessById(pid)) {
                            Program.StopAllSessions(false);
                            Check(observer.WaitForExit(2000), "stop must terminate a session with no usable window");
                        }
                        Check(session.KilledByUs && Program.Sessions.Count == 0, "stop marks captured session and clears tracking");
                    } finally {
                        Program.Sessions.Clear();
                        try { if (!child.HasExited) child.Kill(); } catch { }
                    }
                }
                Console.WriteLine("PASS ScreenPowerRegression " + checks + " checks");
                return 0;
            } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
