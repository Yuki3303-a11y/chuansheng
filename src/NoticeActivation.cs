using Microsoft.Win32;
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PhoneAudioTray
{
    [ComVisible(true), Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INotificationActivationCallback
    {
        void Activate([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, IntPtr inputs, uint count);
    }

    [ComVisible(true), Guid("5DECBBD3-3907-45EB-BD98-1228BC7DCBC3"), ClassInterface(ClassInterfaceType.None)]
    public sealed class PhoneToastCallback : INotificationActivationCallback
    {
        public void Activate(string appId, string arguments, IntPtr inputs, uint count)
        {
            if (appId == Toast.AppId) NoticeActivation.Dispatch(arguments);
        }
    }

    internal static class NoticeActivation
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SetCurrentProcessExplicitAppUserModelID(string appId);
        private static int cookie;
        // A live event and COM activation can report the same Windows click.
        private static string lastClick;
        private static readonly System.Diagnostics.Stopwatch clickAge = new System.Diagnostics.Stopwatch();
        internal static void Dispatch(string args)
        {
            bool reply = args != null && args.StartsWith("reply-", StringComparison.Ordinal);
            string id = Parse(reply ? args.Substring(6) : args);
            if (id == null) return;
            Program.Post(async () => {
                if (lastClick == args && clickAge.IsRunning && clickAge.ElapsedMilliseconds < 1200) return;
                lastClick = args; clickAge.Restart();
                Program.AppendLog("[通知] 已收到 Windows 卡片点击");
                if (reply) { await ComposeReply(id); return; }
                string result = await OpenAsync(id);
                if (result.StartsWith("ERR")) MessageBox.Show(result, "传声 · 打开手机应用");
            });
        }

        private static async Task ComposeReply(string id)
        {
            string serial;
            var notice = Cooperation.CurrentNotice(id, out serial);
            if (notice == null || !notice.Reply) { MessageBox.Show("此通知的回复入口已失效。", "快捷回复"); return; }
            using (var dialog = new Form { Text = "回复 · " + notice.App, Width = 440, Height = 220,
                StartPosition = FormStartPosition.CenterScreen, MinimizeBox = false, MaximizeBox = false }) {
                var heading = new Label { Text = notice.Title, Dock = DockStyle.Top, Height = 36, AutoEllipsis = true };
                var edit = new TextBox { Multiline = true, MaxLength = 2000, Dock = DockStyle.Fill };
                var send = new Button { Text = "发送", Dock = DockStyle.Bottom, Enabled = false, DialogResult = DialogResult.OK };
                edit.TextChanged += (s,e) => send.Enabled = Cooperation.ValidReplyText(edit.Text);
                dialog.Controls.Add(edit); dialog.Controls.Add(heading); dialog.Controls.Add(send);
                dialog.Shown += (s,e) => edit.Focus();
                if (dialog.ShowDialog() != DialogResult.OK) return;
                if (Cooperation.CurrentNotice(id, out serial) != notice) { MessageBox.Show("通知已更新，请重新选择。"); return; }
                MessageBox.Show(await Cooperation.ReplyAsync(notice.Key, notice.Time, edit.Text), "快捷回复");
            }
        }

        internal static string Parse(string value)
        {
            return value != null && Regex.IsMatch(value, @"\A[a-f0-9]{32}\z") ? value : null;
        }

        internal static void Register()
        {
            SetCurrentProcessExplicitAppUserModelID(Toast.AppId);
            var type = typeof(PhoneToastCallback);
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\" + type.GUID.ToString("B") + @"\LocalServer32"))
                key.SetValue("", "\"" + Application.ExecutablePath + "\" -Embedding");
            cookie = new RegistrationServices().RegisterTypeForComClients(type,
                RegistrationClassContext.LocalServer, RegistrationConnectionType.MultipleUse);
            Toast.EnsureAppId();
        }

        internal static void Close()
        {
            if (cookie != 0) { new RegistrationServices().UnregisterTypeForComClients(cookie); cookie = 0; }
        }

        // StatusBarNotification keys begin with the Android user id and source package.
        internal static string LaunchArgs(string key, string package)
        {
            if (key == null || package == null || !Regex.IsMatch(package, @"\A[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)*\z")) return null;
            string[] parts = key.Split(new[] {'|'}, 3);
            int user;
            if (parts.Length != 3 || parts[1] != package ||
                !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out user)) return null;
            return " --user " + user.ToString(CultureInfo.InvariantCulture) +
                " -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p " + package;
        }

        internal static string Component(string output, string package)
        {
            return output.Split(new[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .FirstOrDefault(s => s.StartsWith(package + "/", StringComparison.Ordinal) &&
                    Regex.IsMatch(s.Substring(package.Length + 1), @"\A\.?[A-Za-z_$][A-Za-z0-9_.$]*\z"));
        }

        internal static async Task<string> OpenAsync(string id)
        {
            string serial;
            var notice = Cooperation.CurrentNotice(id, out serial);
            if (notice == null) return "ERR 通知已更新、已撤回或手机协作未连接。";
            var args = LaunchArgs(notice.Key, notice.Package);
            if (args == null) return "ERR 无法识别这条通知的来源应用。";
            try {
                string error;
                bool alreadyMirroring;
                lock (Program.Sessions) alreadyMirroring = Program.Sessions.Any(s => s.Serial == serial && s.IsVideo);
                var video = Program.NotificationMirror(serial, out error);
                if (video == null) return "ERR " + error;
                IntPtr window = IntPtr.Zero;
                for (int i = 0; i < 80; i++) {
                    if (video.Proc.HasExited) break;
                    window = NativeWin.FindWindowByPid(video.Proc.Id);
                    if (window != IntPtr.Zero) break;
                    await Task.Delay(100);
                }
                if (window == IntPtr.Zero) return "ERR 投屏窗口未就绪，请检查手机连接。";
                string adb = "-s " + Transfer.Arg(serial) + " shell ";
                if (NativeWin.IsIconic(window)) NativeWin.ShowWindow(window, 9);
                NativeWin.SetForegroundWindow(window);
                if (alreadyMirroring) {
                    await Task.Run(() => {
                        var powerState = Transfer.RunFileCommand(adb + "dumpsys power", 4000);
                        if (Regex.IsMatch(powerState, @"mWakefulness=(Asleep|Dozing)\b", RegexOptions.IgnoreCase))
                            Transfer.RunFileCommand(adb + "input keyevent KEYCODE_WAKEUP", 3000);
                    });
                    string power = ScreenPower.Request(video, true);
                    if (power.StartsWith("ERR")) return power;
                }
                // Android dismisses swipe/trusted keyguards, and keeps secure authentication on screen.
                // Never send credentials or alter the device's lock policy.
                try { await Task.Run(() => Transfer.RunFileCommand(adb + "wm dismiss-keyguard", 5000)); }
                catch (System.IO.IOException) { Program.AppendLog("[通知] Android 保留锁屏验证"); }
                var resolved = await Task.Run(() => Transfer.RunFileCommand(adb + "cmd package resolve-activity --brief" + args, 5000));
                var component = Component(resolved, notice.Package);
                if (component == null) return "ERR 投屏已打开；这条系统服务或应用通知没有可打开的桌面入口。";
                string current;
                if (Cooperation.CurrentNotice(id, out current) != notice || current != serial)
                    return "ERR 通知或 USB 会话已变更，请点击最新通知。";
                if (NativeWin.IsIconic(window)) NativeWin.ShowWindow(window, 9);
                NativeWin.SetForegroundWindow(window);
                var output = await Task.Run(() => Transfer.RunFileCommand(adb + "am start" + args + " -f 0x10200000 -n " + Transfer.ShellQ(component), 6500));
                if (output.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 || output.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "ERR 投屏已打开；此应用没有可打开的入口，或手机限制了启动。";
                return "OK";
            } catch (Exception) { return "ERR 无法打开手机应用，请检查 USB 连接、手机解锁状态和应用启动权限。"; }
        }
    }
}
