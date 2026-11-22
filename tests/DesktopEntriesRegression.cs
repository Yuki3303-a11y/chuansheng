using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PhoneAudioTray
{
    internal static class DesktopEntriesRegression
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CommandLineToArgvW(string command, out int count);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr handle);

        private static void Check(bool pass, string message)
        {
            if (!pass) throw new Exception("FAIL: " + message);
        }

        private static string[] SplitCommand(string command)
        {
            int count;
            var argv = CommandLineToArgvW(command, out count);
            Check(argv != IntPtr.Zero, "Windows can parse Explorer command line");
            try
            {
                var args = new string[count];
                for (int i = 0; i < count; i++)
                    args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return args;
            }
            finally { LocalFree(argv); }
        }

        private static int FakeAdb(string[] args)
        {
            const string serial = "synthetic-usb";
            if (args.Length == 2 && args[0] == "-d" && args[1] == "get-serialno")
            {
                if (Environment.GetEnvironmentVariable("PAT_TEST_EXPLORER_USB") == "1")
                {
                    Console.WriteLine(serial);
                    return 0;
                }
                Console.Error.WriteLine("no devices found");
                return 1;
            }
            if (args.Length < 4 || args[0] != "-s" || args[1] != serial) return 1;
            if (args[2] == "push" && args.Length == 5 && File.Exists(args[3]) &&
                args[4] == "/sdcard/Download/" + Path.GetFileName(args[3])) return 0;
            if (args[2] != "shell") return 1;
            if (args[3].StartsWith("stat ", StringComparison.Ordinal)) Console.WriteLine("7");
            return 0;
        }

        public static int Main(string[] args)
        {
            if (args.Length > 0) return FakeAdb(args);
            typeof(Program).GetField("_adb", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, Assembly.GetExecutingAssembly().Location);
            Toast.Enabled = false;
            Environment.SetEnvironmentVariable("PAT_TEST_EXPLORER_USB", null);
            var keyPath = @"Software\PhoneAudioTray.Tests\DesktopEntries." + Guid.NewGuid().ToString("N");
            var directory = Path.Combine(Path.GetTempPath(), "传声 协作入口 " + Guid.NewGuid().ToString("N"));
            var selected = Path.Combine(directory, "中文 文件 & 100% (副本).txt");
            var exe = Path.Combine(directory, "传声 工具.exe");
            var otherExe = Path.Combine(directory, "新版本.exe");
            const string verb = @"Software\Classes\*\shell\PhoneAudioTray.SendToPhone";
            const string child = @"ExtendedSubCommandsKey\shell\Send";
            Directory.CreateDirectory(directory);
            File.WriteAllText(selected, "example");
            try
            {
                using (var root = Registry.CurrentUser.CreateSubKey(keyPath))
                {
                    Shortcut.SetExplorerSend(root, exe, true);
                    using (var parent = root.OpenSubKey(verb))
                    using (var send = parent.OpenSubKey(child))
                    using (var command = send.OpenSubKey("command"))
                    {
                        Check((string)parent.GetValue("MUIVerb") == "传声" &&
                              (string)send.GetValue("MUIVerb") == "发送到手机", "Explorer displays a cascade with one send action");
                        Check((string)parent.GetValue("MultiSelectModel") == "Single" &&
                              (string)send.GetValue("MultiSelectModel") == "Single", "Both menu levels accept only one selected file");
                        var template = (string)command.GetValue(null);
                        Check(template == Transfer.Arg(exe) + " --explorer-send \"%1\"", "Explorer uses a quoted executable and file argument");
                        var parsed = SplitCommand(template.Replace("%1", selected));
                        Check(parsed.Length == 3 && parsed[0] == exe && parsed[1] == "--explorer-send" &&
                              parsed[2] == selected, "Win32 preserves Unicode, spaces and shell metacharacters");
                        var push = Cli.BuildExplorerPushCommand(new[] { parsed[1], parsed[2] });
                        Check(push == "explorer-send " + selected, "Explorer forwards the selected path through IPC");
                        Program.Sessions.Clear();
                        Check(Commands.Execute(push).StartsWith("ERR 还没有连接手机", StringComparison.Ordinal),
                            "A running tray without a connected phone reports it");
                        Environment.SetEnvironmentVariable("PAT_TEST_EXPLORER_USB", "1");
                        Program.BaseDir = directory;
                        Check(Commands.Execute(push).StartsWith("OK 已推送", StringComparison.Ordinal),
                            "Explorer can push to the single wired phone without a scrcpy session");
                        Check(Commands.Execute("push " + selected) == "ERR 还没有连接手机",
                            "The regular CLI keeps its existing session selection");
                        Check(Cli.BuildExplorerPushCommand(new[] { parsed[1], directory }) == null,
                            "Explorer rejects a directory");
                        Check(Cli.BuildExplorerPushCommand(new[] { parsed[1], selected, selected }) == null,
                            "Explorer rejects multiple arguments");
                    }

                    Shortcut.SetExplorerSend(root, otherExe, true);
                    Check(!Shortcut.SetExplorerSend(root, exe, false), "Old executable has no ownership");
                    using (var command = root.OpenSubKey(verb + "\\" + child + @"\command"))
                        Check((string)command.GetValue(null) == Transfer.Arg(otherExe) + " --explorer-send \"%1\"",
                            "Old executable cannot remove the newer executable's verb");
                    Shortcut.SetExplorerSend(root, otherExe, false);
                    using (var parent = root.OpenSubKey(verb)) Check(parent == null, "Owner removes its menu on exit");

                    using (var unowned = root.CreateSubKey(verb)) unowned.SetValue("MUIVerb", "Keep this menu");
                    Shortcut.SetExplorerSend(root, exe, false);
                    bool declined = false;
                    try { Shortcut.SetExplorerSend(root, exe, true); }
                    catch (InvalidOperationException) { declined = true; }
                    Check(declined, "Registration does not replace a conflicting unowned verb");
                    using (var unowned = root.OpenSubKey(verb))
                        Check((string)unowned.GetValue("MUIVerb") == "Keep this menu", "Cleanup preserves an unowned verb");
                }
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(keyPath, false);
                File.Delete(selected);
                Directory.Delete(directory);
            }

            string dump = "Tethering:\r\n Configuration:\r\n  mUsbTetheringFunction: RNDIS\r\n Tether state:\r\n";
            Func<string, string> active = state => UsbTether.FindTetheredInterface(dump + state);
            Check(active("  rndis0 - TetheredState - lastError = 0\r\n  Upstream wanted: true") == "rndis0",
                "A successfully tethered RNDIS interface is active");
            Check(active("  usb0 - TetheredState - lastError = 0\n") == "usb0", "Accept the alternate USB interface name");
            Check(active("  rndis0 - AvailableState - lastError = 0\r\n") == null, "Selected RNDIS gadget does not confirm sharing");
            Check(active("  wlan1 - TetheredState - lastError = 0\r\n") == null, "Wi-Fi hotspot does not confirm USB tethering");
            Check(active("  rndis0 - TetheredState - lastError = 12\n") == null, "Failed USB state does not confirm sharing");
            Check(active(" Hardware offload:\n  rndis0 - TetheredState - lastError = 0\n") == null,
                "Historical information outside the current tethering block does not confirm sharing");
            Console.WriteLine("PASS Explorer single-file quoting, IPC, registry ownership and USB tethering state");
            return 0;
        }
    }
}
