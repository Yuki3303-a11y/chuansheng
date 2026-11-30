using System;
using System.Collections.Generic;
using Windows.UI.Notifications;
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
        private static readonly Dictionary<string, ToastNotification> published = new Dictionary<string, ToastNotification>();
        private static ToastNotifier notifier;
        private const string Group = "phone";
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
                + "</binding></visual><actions><action content=\"熄屏打开\" arguments=\"" + n.OpenId + "\"/>"
                + (n.Reply ? "<action content=\"快捷回复\" arguments=\"reply-" + n.OpenId + "\"/>" : "")
                + "</actions><audio silent=\"true\"/></toast>";
        }
        internal static void Send(string action, PhoneNotification notification, bool silent)
        {
            lock (Gate) {
                try {
                    if (action == "upsert" && !Toast.Enabled) return;
                    if (notifier == null) {
                        Toast.EnsureAppId();
                        notifier = ToastNotificationManager.CreateToastNotifier(Toast.AppId);
                        ToastNotificationManager.History.RemoveGroup(Group, Toast.AppId);
                    }
                    if (action == "clear") {
                        foreach (var entry in published.Values) entry.Activated -= Activated;
                        published.Clear();
                        ToastNotificationManager.History.RemoveGroup(Group, Toast.AppId);
                        return;
                    }
                    string tag = Tag(notification.Key);
                    ToastNotification old;
                    if (published.TryGetValue(tag, out old)) { old.Activated -= Activated; published.Remove(tag); }
                    if (action == "remove") {
                        ToastNotificationManager.History.Remove(tag, Group, Toast.AppId);
                        return;
                    }
                    var xml = new Windows.Data.Xml.Dom.XmlDocument();
                    xml.LoadXml(Xml(notification));
                    var toast = new ToastNotification(xml) {
                        Tag = tag, Group = Group, SuppressPopup = silent, ExpirationTime = DateTimeOffset.Now.AddDays(1)
                    };
                    toast.Activated += Activated;
                    published[tag] = toast;
                    notifier.Show(toast);
                } catch (Exception e) { Program.AppendLog("[通知] Windows 通知操作失败 " + e.GetType().Name + " " + e.HResult); }
            }
        }

        private static void Activated(ToastNotification sender, object data)
        {
            var args = data as ToastActivatedEventArgs;
            string argument = args == null ? null : args.Arguments;
            NoticeActivation.Dispatch(string.IsNullOrEmpty(argument) ? sender.Content.DocumentElement.GetAttribute("launch") : argument);
        }

        internal static void Close()
        {
            lock (Gate) {
                if (notifier != null) Send("clear", null, true);
                notifier = null;
            }
        }
    }
}
