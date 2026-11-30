using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace PhoneAudioTray
{
    internal sealed class PhoneNotification
    {
        internal readonly string OpenId = Guid.NewGuid().ToString("N");
        internal string Key, Package, App, Title, Text;
        internal long Time;
        internal bool Reply, Quiet;
        internal string TimeText { get { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(Time).ToLocalTime().ToString("HH:mm:ss"); } }
        internal bool Same(PhoneNotification other) { return other != null && Package == other.Package && App == other.App && Title == other.Title && Text == other.Text && Time == other.Time && Reply == other.Reply && Quiet == other.Quiet; }
        internal static PhoneNotification Parse(IDictionary<string, object> value)
        {
            var n = new PhoneNotification {
                Key = UsbProtocol.Text(value, "key", 1024), Package = UsbProtocol.Text(value, "package", 256),
                App = UsbProtocol.Text(value, "app", 256), Title = UsbProtocol.Text(value, "title", 512),
                Text = UsbProtocol.Text(value, "text", 4000), Reply = UsbProtocol.Flag(value, "reply"), Quiet = UsbProtocol.Flag(value, "quiet")
            };
            object time; decimal number;
            if (n.Key.Length == 0 || n.Package.Length == 0 || !value.TryGetValue("time", out time)
                || (time is string) || !decimal.TryParse(Convert.ToString(time, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
                || number < 0 || number > 253402300799000L) throw new InvalidDataException("Invalid notification metadata");
            n.Time = (long)number; return n;
        }
    }
    internal sealed class PhoneNotifications
    {
        private readonly object gate = new object();
        private readonly Dictionary<string, PhoneNotification> items = new Dictionary<string, PhoneNotification>();
        private HashSet<string> seen;
        private long revision;
        internal long Revision { get { lock (gate) return revision; } }
        // Injectable sink keeps local tests away from the real Windows notification center.
        internal Action<string, PhoneNotification, bool> Sink = PhoneToast.Send;
        internal bool CanReply(string key, long time) { lock (gate) { PhoneNotification value; return key != null && items.TryGetValue(key, out value) && value.Reply && value.Time == time; } }
        internal PhoneNotification[] Snapshot() { lock (gate) return items.Values.OrderByDescending(n => n.Time).ToArray(); }
        internal void BeginSnapshot() { lock (gate) { if (seen != null) throw new InvalidDataException("Nested notification snapshot"); seen = new HashSet<string>(); } }
        internal void EndSnapshot()
        {
            lock (gate) {
                if (seen == null) throw new InvalidDataException("Unexpected notification snapshot end");
                foreach (var key in items.Keys.Where(k => !seen.Contains(k)).ToArray()) { var old = items[key]; items.Remove(key); revision++; Sink("remove", old, true); }
                seen = null;
            }
        }
        internal void Upsert(IDictionary<string, object> message)
        {
            var n = PhoneNotification.Parse(message);
            lock (gate) {
                if (seen != null) {
                    if (seen.Count >= 500 && !seen.Contains(n.Key)) throw new InvalidDataException("Notification snapshot exceeds limit");
                    seen.Add(n.Key);
                }
                PhoneNotification previous;
                if (items.TryGetValue(n.Key, out previous) && n.Same(previous)) return;
                if (!items.ContainsKey(n.Key) && items.Count >= 500) {
                    var oldest = items.Values.OrderBy(x => x.Time).First(); items.Remove(oldest.Key); revision++; Sink("remove", oldest, true);
                }
                bool newContent = previous == null || (n.Time > previous.Time && (n.Title != previous.Title || n.Text != previous.Text));
                items[n.Key] = n; revision++;
                Sink("upsert", n, seen != null || n.Quiet || !newContent);
            }
        }
        internal void Remove(string key) { lock (gate) { PhoneNotification old; if (items.TryGetValue(key, out old)) { items.Remove(key); revision++; Sink("remove", old, true); } } }
        internal void Clear() { lock (gate) { items.Clear(); seen = null; revision++; Sink("clear", null, true); } }
    }
    internal static class PhoneToast
    {
        private static readonly object Gate = new object();
        private static Process process;
        private static StreamWriter input;
        private static string scriptPath;
        private const int IdleMilliseconds = 60000;
        private static readonly Stopwatch lastUse = new Stopwatch();
        private static readonly System.Threading.Timer idleTimer = new System.Threading.Timer(ReleaseIdle, null, -1, -1);
        private static bool initialized;
        private static bool mayHaveNotifications;

        private static void ReleaseIdle(object unused)
        {
            lock (Gate) {
                if (process == null) return;
                long remaining = IdleMilliseconds - lastUse.ElapsedMilliseconds;
                if (remaining <= 0) Close();
                else idleTimer.Change((int)remaining, -1);
            }
        }

        internal static string Tag(string key)
        {
            using (var hash = SHA256.Create()) return UsbProtocol.Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(key))).Substring(0, 16);
        }
        private static string SafeXml(string text)
        {
            var b = new StringBuilder();
            for (int i = 0; i < text.Length; i++) {
                char c = text[i];
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { b.Append(c).Append(text[++i]); }
                else if (XmlConvert.IsXmlChar(c)) b.Append(c);
            }
            return SecurityElement.Escape(b.ToString());
        }
        internal static string Xml(PhoneNotification n)
        {
            // Windows can render a generic "New notification" when displayTimestamp has seven fractional digits.
            string stamp = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(n.Time)
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string app = SafeXml(n.App).Trim(), title = SafeXml(n.Title).Trim(), body = SafeXml(n.Text);
            if (app.Length == 0) app = SafeXml(n.Package);
            string heading = title.Length == 0 || title == app ? app : app + " · " + title;
            return "<toast activationType=\"foreground\" launch=\"" + n.OpenId + "\" displayTimestamp=\"" + stamp + "\"><visual><binding template=\"ToastGeneric\">"
                + "<text hint-maxLines=\"2\">" + heading + "</text>"
                + (string.IsNullOrWhiteSpace(body) ? "" : "<text hint-maxLines=\"4\">" + body + "</text>")
                + "</binding></visual><audio silent=\"true\"/></toast>";
        }
        internal static void Send(string action, PhoneNotification notification, bool silent)
        {
            lock (Gate) {
                try {
                    if (action == "upsert" && !Toast.Enabled) return;
                    if (action == "clear" && !mayHaveNotifications && process == null) return;
                    Ensure();
                    if (!initialized) {
                        input.WriteLine("{\"type\":\"clear\"}");
                        initialized = true;
                    }
                    var message = UsbProtocol.Message(action);
                    if (notification != null) { message["tag"] = Tag(notification.Key); message["xml"] = Xml(notification); }
                    message["silent"] = silent;
                    if (action == "upsert") mayHaveNotifications = true;
                    if (!input.WriteLineAsync(UsbProtocol.Serializer().Serialize(message)).Wait(2000)) throw new TimeoutException();
                    if (action == "clear") mayHaveNotifications = false;
                    lastUse.Restart();
                    idleTimer.Change(IdleMilliseconds, -1);
                } catch { Program.AppendLog("[协作] Windows 通知显示失败；可在协作窗口查看。"); Close(); }
            }
        }
        private static void Ensure()
        {
            if (process != null && !process.HasExited) return;
            Close(); Toast.EnsureAppId();
            scriptPath = Path.Combine(Path.GetTempPath(), "transmit-phone-toast-" + Guid.NewGuid().ToString("N") + ".ps1");
            // Fixed code only; titles/bodies arrive as data on stdin and never enter script source.
            File.WriteAllText(scriptPath, @"
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)
[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
$app = 'PhoneAudioTray.App'
$group = 'phone'
while (($line = [Console]::ReadLine()) -ne $null) {
  try {
    $m = ConvertFrom-Json -InputObject $line
    if ($m.type -eq 'clear') { [Windows.UI.Notifications.ToastNotificationManager]::History.RemoveGroup($group,$app); continue }
    if ($m.type -eq 'remove') { [Windows.UI.Notifications.ToastNotificationManager]::History.Remove($m.tag,$group,$app); continue }
    if ($m.type -ne 'upsert') { continue }
    $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
    $xml.LoadXml($m.xml)
    $toast = New-Object Windows.UI.Notifications.ToastNotification $xml
    $toast.Tag = $m.tag
    $toast.Group = $group
    $toast.SuppressPopup = [bool]$m.silent
    $toast.ExpirationTime = [DateTimeOffset]::Now.AddDays(1)
    [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show($toast)
  } catch { [Console]::Error.WriteLine('notification operation failed') }
}
", new UTF8Encoding(true));
            process = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File " + Transfer.Arg(scriptPath)) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true,
                StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
            });
            process.ErrorDataReceived += (s,e) => { if (e.Data != null) Program.AppendLog("[协作] Windows 通知中心未接受更新。"); };
            input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            process.BeginErrorReadLine(); process.BeginOutputReadLine(); JobObject.Add(process);
        }
        internal static void Close()
        {
            lock (Gate) {
                if (process != null) {
                    try { process.StandardInput.BaseStream.Close(); if (!process.WaitForExit(1000)) process.Kill(); } catch { try { process.Kill(); } catch { } }
                    process.Dispose(); process = null;
                    input = null;
                }
                if (scriptPath != null) { try { File.Delete(scriptPath); } catch { } scriptPath = null; }
            }
        }
    }
}
