using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace PhoneAudioTray
{
    internal static class UsbTether
    {
        private const string StatusCommand = "shell dumpsys tethering --short";
        private const int ConfirmTimeoutMs = 12000;
        private const string ActiveMessage = "手机已启用 USB 网络共享。请在 Windows 的网络设置中确认 USB 网卡已连接。";
        private static readonly Regex ActiveUsbInterface =
            new Regex(@"^((?:rndis|usb|ncm)[0-9]+)\s+-\s+TetheredState\s+-\s+lastError\s*=\s*0$");

        internal static string FindTetheredInterface(string dump)
        {
            // Restrict the match to live interface state. Configuration and history can mention RNDIS even when it is off.
            int stateIndent = -1;
            foreach (var line in dump.Split('\n'))
            {
                var state = line.Trim();
                if (state.Length == 0) continue;
                int indent = line.Length - line.TrimStart().Length;
                if (stateIndent < 0)
                {
                    if (state == "Tether state:") stateIndent = indent;
                    continue;
                }
                if (indent <= stateIndent) break;
                var match = ActiveUsbInterface.Match(state);
                if (match.Success) return match.Groups[1].Value;
            }
            return null;
        }

        internal static string UsbSerial()
        {
            try { return Cooperation.UsbSerial(); }
            catch (IOException)
            {
                throw new InvalidOperationException("请只连接一台手机，并在手机上允许 USB 调试。");
            }
        }

        internal static string Enable(string serial)
        {
            var prefix = "-s " + Transfer.Arg(serial) + " ";
            if (FindTetheredInterface(Program.RunAdb(prefix + StatusCommand, 2000)) != null) return ActiveMessage;

            // Switching the USB gadget can interrupt this command and temporarily remove its ADB transport.
            Program.RunAdb(prefix + "shell svc usb setFunctions rndis", 3000);
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < ConfirmTimeoutMs)
            {
                Thread.Sleep(500);
                var remaining = ConfirmTimeoutMs - (int)wait.ElapsedMilliseconds;
                if (remaining <= 0) break;
                if (FindTetheredInterface(Program.RunAdb(prefix + StatusCommand, Math.Min(2000, remaining))) != null)
                    return ActiveMessage;
            }
            throw new InvalidOperationException("未能确认手机已启用 USB 网络共享。请点「打开手机共享设置」，再在手机上开启「USB 网络共享」。");
        }

        internal static string OpenSettings()
        {
            var prefix = "-s " + Transfer.Arg(UsbSerial()) + " ";
            const string manual = "请在手机的热点和网络共享设置中手动开启「USB 网络共享」。";
            try
            {
                var result = Transfer.RunFileCommand(prefix + "shell am start -a android.settings.TETHER_SETTINGS", 5000);
                if (result.IndexOf("Starting: Intent", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    result.IndexOf("Error", StringComparison.OrdinalIgnoreCase) < 0 &&
                    result.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) < 0) return null;
            }
            catch (IOException) { }
            throw new InvalidOperationException("无法打开手机共享设置。" + manual);
        }
    }
}
