using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace PhoneAudioTray
{
    // Opt-in only: temporarily wakes the selected phone and opens an isolated video window.
    // Does not record frames, read notifications, or alter the existing audio session.
    internal static class ScreenPowerDeviceCheck
    {
        private static string serial;
        private static string Adb(string command) { return Transfer.RunFileCommand("-s " + Transfer.Arg(serial) + " shell " + command, 5000); }
        private static bool WaitState(string state)
        {
            for (int i = 0; i < 20; i++) {
                // DisplayManager tracks logical wakefulness, not scrcpy's physical panel power.
                if (Adb("dumpsys SurfaceFlinger").IndexOf("powerMode=" + state, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                Thread.Sleep(250);
            }
            return false;
        }
        private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length != 2) { Console.Error.WriteLine("Usage: ScreenPowerDeviceCheck <runtime> <serial>"); return 2; }
            serial = args[1];
            typeof(Program).GetField("_adb", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, Path.Combine(args[0], "adb.exe"));
            bool asleep = !Adb("dumpsys power").Contains("mWakefulness=Awake");
            string stay = Adb("settings get global stay_on_while_plugged_in").Trim();
            Process process = null;
            try {
                process = Process.Start(new ProcessStartInfo(Path.Combine(args[0], "scrcpy.exe"),
                    "-s " + Transfer.Arg(serial) + " --no-audio --no-clipboard-autosync --max-size=480 --max-fps=5 --window-title=Transmit-screen-test"
                    + ScreenPower.LaunchArguments(true, true)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
                process.OutputDataReceived += (s,e) => { if (e.Data != null) Console.WriteLine(e.Data); };
                process.ErrorDataReceived += (s,e) => { if (e.Data != null) Console.WriteLine(e.Data); };
                process.BeginOutputReadLine(); process.BeginErrorReadLine();
                for (int i = 0; i < 40 && !process.HasExited && NativeWin.FindWindowByPid(process.Id) == IntPtr.Zero; i++) Thread.Sleep(200);
                Check(!process.HasExited, "isolated video session remains running");
                Check(WaitState("OFF"), "physical display reports OFF at startup");
                Check(Adb("dumpsys power").Contains("mWakefulness=Awake"), "Android remains awake while physical display is off");
                Console.WriteLine("Waiting up to 45 seconds: focus the Transmit-screen-test window to permit shortcut injection.");
                for (int i = 0; i < 180 && NativeWin.GetForegroundWindow() != NativeWin.FindWindowByPid(process.Id); i++) Thread.Sleep(250);
                var session = new Session { Proc = process, Serial = serial, IsVideo = true };
                int pid = process.Id;
                var result = ScreenPower.Request(session, false); Console.WriteLine(result);
                Check(result.StartsWith("OK") && WaitState("ON"), "live screen-on shortcut changes reported physical display state");
                result = ScreenPower.Request(session, true); Console.WriteLine(result);
                Check(result.StartsWith("OK") && WaitState("OFF"), "live screen-off shortcut changes reported physical display state");
                Check(!process.HasExited && process.Id == pid, "live toggles preserve scrcpy process");
                Check(process.CloseMainWindow() && process.WaitForExit(8000), "video closes normally");
                Check(WaitState("ON"), "native cleanup restores display output");
                for (int i = 0; i < 20 && Adb("settings get global stay_on_while_plugged_in").Trim() != stay; i++) Thread.Sleep(250);
                Check(Adb("settings get global stay_on_while_plugged_in").Trim() == stay, "native cleanup restores original stay-awake setting");
                return 0;
            } catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
            finally {
                if (process != null) { try { if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); } } catch { } process.Dispose(); }
                Thread.Sleep(1000);
                if (asleep) { try { Adb("input keyevent 223"); } catch { } }
            }
        }
    }
}
