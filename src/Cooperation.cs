using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PhoneAudioTray
{
    internal sealed class CooperationSettings
    {
        public string Serial = "";
        public string ProtectedToken = "";
        public bool Enabled;
        public bool Notifications;
        public bool Control;
        public bool Reply;
        public bool Lock;
        public bool Files;
        public int OwnedHostPort;
    }

    internal static class Cooperation
    {
        private static readonly object Gate = new object(), SendGate = new object(), SaveGate = new object();
        private static CooperationSettings settings = new CooperationSettings();
        private static CancellationTokenSource cancel;
        private static Task worker;
        private static TcpClient client;
        private static TcpListener listener;
        private static string state = "未配对";
        private static bool authenticated;
        private static UsbFiles fileSession;
        private sealed class MappingConflictException : IOException { }
        private sealed class PendingReply
        {
            internal TcpClient Connection;
            internal readonly TaskCompletionSource<string> Completion = new TaskCompletionSource<string>();
        }
        private static readonly Dictionary<string, PendingReply> replies = new Dictionary<string, PendingReply>();
        internal static int ReplyTimeoutMs = 15000;
        private static RemoteControl controls = new RemoteControl();
        internal static event Action Changed;
        internal static readonly PhoneNotifications Notifications = new PhoneNotifications();
        private static string SettingsFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneAudioTray", "cooperation.json"); } }
        internal static string State { get { lock (Gate) return state; } }
        internal static UsbFiles Files { get { lock (Gate) return authenticated ? fileSession : null; } }
        internal static PhoneNotification CurrentNotice(string id, out string serial)
        {
            lock (Gate) {
                serial = settings.Serial;
                return Active(client, CancellationToken.None) && settings.Notifications ?
                    Notifications.Snapshot().FirstOrDefault(n => n.OpenId == id) : null;
            }
        }
        internal static CooperationSettings Settings { get { lock (Gate) return UsbProtocol.Serializer().Deserialize<CooperationSettings>(UsbProtocol.Serializer().Serialize(settings)); } }
        private static void SetState(string value) { lock (Gate) state = value; RaiseChanged(); }
        private static void RaiseChanged() { var changed = Changed; if (changed != null) try { changed(); } catch { } }
        internal static void Initialize()
        {
            try {
                if (File.Exists(SettingsFile)) {
                    var file = new FileInfo(SettingsFile);
                    if (file.Length > 32768) throw new InvalidDataException();
                    var loaded = UsbProtocol.Serializer().Deserialize<CooperationSettings>(File.ReadAllText(SettingsFile));
                    if (loaded == null || !ValidSerial(loaded.Serial)) throw new InvalidDataException();
                    UnlockToken(loaded); lock (Gate) settings = loaded;
                    SetState(loaded.Enabled ? "等待已配对 USB 手机" : "协作已暂停");
                }
            } catch { SetState("配对配置无法读取，请重新配对"); }
            Start();
        }
        internal static bool ValidSerial(string serial) { return serial != null && Regex.IsMatch(serial, @"\A[A-Za-z0-9._-]{1,128}\z") && !serial.StartsWith("emulator-", StringComparison.Ordinal); }
        private static string UnlockToken(CooperationSettings value)
        {
            string token = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value.ProtectedToken), null, DataProtectionScope.CurrentUser));
            UsbProtocol.Token(token); return token;
        }
        private static void Save()
        {
            lock (SaveGate) {
                var dir = Path.GetDirectoryName(SettingsFile); Directory.CreateDirectory(dir);
                var temp = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try {
                    File.WriteAllText(temp, UsbProtocol.Serializer().Serialize(Settings), new UTF8Encoding(false));
                    if (File.Exists(SettingsFile)) File.Replace(temp, SettingsFile, null); else File.Move(temp, SettingsFile);
                } finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
        internal static string UsbSerial()
        {
            string serial = Transfer.RunFileCommand("-d get-serialno", 5000).Trim();
            if (!ValidSerial(serial) || serial == "unknown") throw new InvalidOperationException("请只连接一台已授权 USB 手机，再重试。");
            return serial;
        }
        internal static void Pair()
        {
            string serial = UsbSerial();
            string token = UsbProtocol.RandomHex();
            // Token is passed only to this explicit local component. Never log arguments/errors.
            string output;
            try {
                output = Transfer.RunFileCommand("-s " + Transfer.Arg(serial) + " shell am start -n io.github.chuansheng.companion/.MainActivity --es pair_token " + token + " --es pair_name " + Transfer.ShellQ("Transmit Windows"), 8000);
            } catch { throw new InvalidOperationException("无法打开手机配套程序。请先安装 APK 并允许 USB 调试。"); }
            if (output.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 || output.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new InvalidOperationException("手机配套程序未安装或未能打开。");
            Stop();
            lock (Gate) settings = new CooperationSettings { Serial = serial, Enabled = true,
                ProtectedToken = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser)) };
            Save(); SetState("等待手机确认配对并启动协作"); Start();
        }
        internal static void Permissions(bool notifications, bool control, bool reply, bool allowLock)
        {
            UpdatePermissions(notifications, control, reply, allowLock);
            Save();
            Send(PermissionMessage("permissions")); RaiseChanged();
        }
        internal static void UpdatePermissions(bool notifications, bool control, bool reply, bool allowLock)
        {
            lock (Gate) { settings.Notifications = notifications; settings.Control = control; settings.Reply = reply && notifications; settings.Lock = allowLock && control; if (!settings.Reply) CancelReplies("回复授权已撤销；不会自动重发"); if (!notifications) Notifications.Clear(); }
        }
        internal static void SetFilePermission(bool value)
        {
            lock (Gate) {
                if (settings.Serial.Length == 0) return;
                settings.Files = value;
                if (fileSession != null) fileSession.SetEnabled(value);
            }
            Save();
            Send(PermissionMessage("permissions"));
            RaiseChanged();
        }
        internal static void Enable(bool value)
        {
            lock (Gate) settings.Enabled = value;
            Save();
            if (value) Start(); else { Stop(); SetState("协作已暂停"); }
        }
        internal static void Forget()
        {
            Stop(); lock (Gate) settings = new CooperationSettings();
            lock (SaveGate) if (File.Exists(SettingsFile)) File.Delete(SettingsFile);
            SetState("已撤销电脑配对；可在手机端同时清除");
        }
        private static Dictionary<string, object> PermissionMessage(string type)
        {
            var s = Settings; var message = UsbProtocol.Message(type);
            message["notifications"] = s.Notifications; message["control"] = s.Control;
            message["reply"] = s.Reply; message["lock"] = s.Lock;
            message["files"] = s.Files;
            return message;
        }
        internal static void Start()
        {
            lock (Gate) {
                if (!settings.Enabled || settings.Serial.Length == 0 || (worker != null && !worker.IsCompleted)) return;
                cancel = new CancellationTokenSource(); var token = cancel.Token;
                worker = Task.Run(() => Run(token));
            }
        }
        internal static void Stop()
        {
            Task running;
            lock (Gate) {
                if (cancel != null) cancel.Cancel();
                authenticated = false; CancelReplies("会话已结束；结果未知，不会自动重发");
                CloseFiles();
                if (client != null) client.Close();
                if (listener != null) listener.Stop();
                running = worker;
            }
            if (running != null && !running.Wait(12000)) throw new TimeoutException("协作线程仍在停止，请稍后重试");
            Notifications.Clear();
        }
        internal static bool Send(IDictionary<string, object> message)
        {
            lock (SendGate) {
                TcpClient connection;
                lock (Gate) { if (!authenticated) return false; connection = client; }
                try { if (connection == null) return false; UsbProtocol.Write(connection.GetStream(), message); return true; }
                catch { try { connection.Close(); } catch { } return false; }
            }
        }
        private static bool SendFileFrame(TcpClient expected, CancellationToken token, IDictionary<string, object> message)
        {
            lock (SendGate) {
                lock (Gate) if (!Active(expected, token) || !settings.Files) return false;
                try { UsbProtocol.Write(expected.GetStream(), message); return true; }
                catch { try { expected.Close(); } catch { } return false; }
            }
        }

        // Called with Gate held. A session never survives the socket it authenticated on.
        private static void CloseFiles()
        {
            if (fileSession != null) fileSession.Dispose();
            fileSession = null;
        }
        private static void FinishReply(PendingReply pending, string message)
        {
            // Never run UI/user continuations while holding the session lock.
            Task.Run(() => pending.Completion.TrySetResult(message));
        }
        private static void CancelReplies(string reason)
        {
            foreach (var pending in replies.Values) FinishReply(pending, reason);
            replies.Clear();
        }
        internal static bool ValidReplyText(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 2000 || text.IndexOf('\0') >= 0) return false;
            for (int i = 0; i < text.Length; i++) {
                if (char.IsHighSurrogate(text[i])) { if (++i == text.Length || !char.IsLowSurrogate(text[i])) return false; }
                else if (char.IsLowSurrogate(text[i])) return false;
            }
            return true;
        }
        internal static async Task<string> ReplyAsync(string key, long time, string text)
        {
            if (key == null || key.Length > 1024 || !ValidReplyText(key)) return "通知标识无效";
            if (!ValidReplyText(text)) return "请输入 1–2000 字符的有效回复（不能含空字符）";
            var pending = new PendingReply(); string id = Guid.NewGuid().ToString("N");
            lock (Gate) {
                if (!Active(client, CancellationToken.None) || !settings.Notifications || !settings.Reply || !Notifications.CanReply(key, time))
                    return "通知已失效、连接已断开或回复未获授权";
                if (replies.Count >= 4) return "待确认回复过多，请等待结果";
                pending.Connection = client; replies.Add(id, pending);
            }
            var message = UsbProtocol.Message("reply"); message["id"] = id; message["key"] = key; message["text"] = text; message["time"] = time;
            // One attempt, bound to the exact authenticated socket; never replay after reconnect.
            var send = Task.Run(() => {
                lock (SendGate) lock (Gate) {
                    if (!replies.ContainsKey(id)) return;
                    if (!Active(pending.Connection, CancellationToken.None) || !settings.Reply || !settings.Notifications || !Notifications.CanReply(key, time)) {
                        replies.Remove(id); FinishReply(pending, "发送前授权或通知已失效"); return;
                    }
                    try { UsbProtocol.Write(pending.Connection.GetStream(), message); }
                    catch { replies.Remove(id); FinishReply(pending, "连接失败；结果未知，不会自动重发"); try { pending.Connection.Close(); } catch { } }
                }
            });
            await Task.WhenAny(pending.Completion.Task, Task.Delay(ReplyTimeoutMs)).ConfigureAwait(false);
            lock (Gate) if (replies.Remove(id)) FinishReply(pending, "等待 Android 确认超时；结果未知，不会自动重发");
            return await pending.Completion.Task.ConfigureAwait(false);
        }
        // adb reverse --list rows contain exactly: transport, remote endpoint, local endpoint.
        // -1 means a conflicting/unrecognized mapping; never remove it.
        internal static int ReverseHostPort(string rules)
        {
            int found = 0;
            foreach (string row in rules.Split('\n')) {
                var fields = row.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 2 || fields[1] != "tcp:" + UsbProtocol.Port) continue;
                int port;
                if (found != 0 || fields.Length != 3 || !fields[2].StartsWith("tcp:", StringComparison.Ordinal)
                    || !int.TryParse(fields[2].Substring(4), out port) || port < 1 || port > 65535 || fields[2] != "tcp:" + port) return -1;
                found = port;
            }
            return found;
        }
        private static void Run(CancellationToken token)
        {
            while (!token.IsCancellationRequested) {
                var config = Settings; int hostPort = 0; bool mapped = false;
                try {
                    if (UsbSerial() != config.Serial) throw new InvalidOperationException("等待已配对 USB 手机（当前插入的设备不同）");
                    string secret = UnlockToken(config);
                    var server = new TcpListener(IPAddress.Loopback, 0); server.Start(2);
                    lock (Gate) listener = server;
                    hostPort = ((IPEndPoint)server.LocalEndpoint).Port;
                    int existingPort = ReverseHostPort(Transfer.RunFileCommand("-s " + Transfer.Arg(config.Serial) + " reverse --list", 5000));
                    if (existingPort != 0) {
                        if (existingPort < 0 || existingPort != config.OwnedHostPort) throw new MappingConflictException();
                        Transfer.RunFileCommand("-s " + Transfer.Arg(config.Serial) + " reverse --remove tcp:" + UsbProtocol.Port, 5000);
                    }
                    lock (Gate) settings.OwnedHostPort = hostPort;
                    Save(); // Record ownership before creating mapping, so crash recovery is conservative.

                    Transfer.RunFileCommand("-s " + Transfer.Arg(config.Serial) + " reverse --no-rebind tcp:" + UsbProtocol.Port + " tcp:" + hostPort, 5000);
                    mapped = true; SetState("USB 通道已就绪，等待手机协作");
                    var probe = Stopwatch.StartNew();
                    while (!token.IsCancellationRequested) {
                        if (!server.Pending()) {
                            if (probe.ElapsedMilliseconds > 5000) {
                                if (UsbSerial() != config.Serial) throw new IOException("USB disconnected");
                                // RNDIS re-enumeration can drop reverse while the serial returns before the next probe.
                                var rules = Transfer.RunFileCommand("-s " + Transfer.Arg(config.Serial) + " reverse --list", 2000);
                                if (ReverseHostPort(rules) != hostPort) throw new IOException("USB reverse mapping disappeared");
                                probe.Restart();
                            }
                            token.WaitHandle.WaitOne(100); continue;
                        }
                        var connection = server.AcceptTcpClient();
                        lock (Gate) client = connection;
                        using (connection) {
                            connection.NoDelay = true; connection.ReceiveTimeout = 5000; connection.SendTimeout = 5000;
                            bool phoneFiles;
                            try { phoneFiles = Authenticate(connection, secret); }
                            catch { SetState("手机认证失败或超时，请检查配对"); token.WaitHandle.WaitOne(1000); continue; }
                            lock (Gate) {
                                if (token.IsCancellationRequested || !settings.Enabled || client != connection) throw new OperationCanceledException();
                                if (phoneFiles) {
                                    fileSession = new UsbFiles(UsbFiles.ReceiveDirectory, frame => SendFileFrame(connection, token, frame));
                                    fileSession.SetEnabled(settings.Files);
                                }
                                controls = new RemoteControl(); authenticated = true;
                            }
                            connection.ReceiveTimeout = 45000;
                            SetState("USB 协作已连接 · " + config.Serial);
                            try {
                                while (!token.IsCancellationRequested) Handle(UsbProtocol.Read(connection.GetStream()), connection, token);
                            } finally { lock (Gate) { authenticated = false; CloseFiles(); CancelReplies("会话已结束；结果未知，不会自动重发"); Notifications.Clear(); } }
                        }
                    }
                } catch (Exception ex) {
                    if (!token.IsCancellationRequested) {
                        // No external payload, auth token, notification content, or raw subprocess command in logs.
                        SetState(ex is MappingConflictException ? "USB 协作端口 39871 被未知映射占用；为避免影响其他程序，未移除该映射" : "等待重连（" + ex.GetType().Name + "）；请确认 USB、手机协作及端口未被占用");
                    }
                } finally {
                    lock (Gate) { authenticated = false; CloseFiles(); CancelReplies("会话已结束；结果未知，不会自动重发"); if (client != null) client.Close(); client = null; if (listener != null) listener.Stop(); listener = null; }
                    if (mapped) {
                        try {
                            var rules = Transfer.RunFileCommand("-s " + Transfer.Arg(config.Serial) + " reverse --list", 2000);
                            if (ReverseHostPort(rules) == hostPort)
                                Transfer.RunFileCommand("-s " + Transfer.Arg(config.Serial) + " reverse --remove tcp:" + UsbProtocol.Port, 2000);
                        } catch { }
                    }
                }
                token.WaitHandle.WaitOne(3000);
            }
        }
        private static bool Authenticate(TcpClient connection, string secret)
        {
            var stream = connection.GetStream(); var nonce = UsbProtocol.RandomHex();
            var challenge = UsbProtocol.Message("challenge"); challenge["version"] = 1; challenge["nonce"] = nonce;
            UsbProtocol.Write(stream, challenge);
            var auth = UsbProtocol.Read(stream, 5000);
            object version;
            if (UsbProtocol.Text(auth, "type", 20) != "auth" || !auth.TryGetValue("version", out version) || !(version is int) || (int)version != 1)
                throw new InvalidDataException("Unsupported authentication");
            var phoneNonce = UsbProtocol.Text(auth, "nonce", 64);
            if (!UsbProtocol.Equal(UsbProtocol.Proof(secret, "phone", nonce, phoneNonce), UsbProtocol.Text(auth, "proof", 64)))
                throw new InvalidDataException("Authentication failed");
            var ready = PermissionMessage("ready"); ready["proof"] = UsbProtocol.Proof(secret, "pc", nonce, phoneNonce);
            UsbProtocol.Write(stream, ready);
            return UsbProtocol.Flag(auth, "files");
        }
        private static bool Active(TcpClient expected, CancellationToken token)
        {
            return expected != null && client == expected && authenticated && settings.Enabled && !token.IsCancellationRequested;
        }
        private static void Handle(Dictionary<string, object> message, TcpClient expected, CancellationToken token)
        {
            string type = UsbProtocol.Text(message, "type", 32);
            if (type == "ping" || type.StartsWith("file_", StringComparison.Ordinal)) {
                UsbFiles exchange;
                lock (Gate) {
                    if (!Active(expected, token)) return;
                    exchange = settings.Files ? fileSession : null;
                }
                if (type == "ping") {
                    Send(UsbProtocol.Message("pong"));
                    if (exchange != null) exchange.Expire();
                } else if (exchange != null) exchange.Handle(message);
                return;
            }
            if (type == "result") {
                string id = UsbProtocol.Text(message, "id", 64);
                object ok;
                if (!message.TryGetValue("ok", out ok) || !(ok is bool)) return;
                UsbProtocol.Text(message, "message", 512); // Validate, but do not display untrusted result text.
                lock (Gate) {
                    PendingReply pending;
                    if (!Active(expected, token) || !settings.Reply || !settings.Notifications || !replies.TryGetValue(id, out pending) || pending.Connection != expected) return;
                    replies.Remove(id);
                    FinishReply(pending, (bool)ok ? "Android 已接受回复请求；不代表消息已送达" : "Android 未接受回复；请检查通知是否仍有效及手机授权");
                }
                return;
            }
            if (type == "control") {
                var id = UsbProtocol.Text(message, "id", 64);
                var action = UsbProtocol.Text(message, "action", 32);
                var result = UsbProtocol.Message("result"); result["id"] = id;
                try {
                    lock (Gate) {
                        if (!Active(expected, token) || !settings.Control) throw new InvalidOperationException("电脑未授权控制或会话已结束");
                        controls.Execute(message, settings.Lock);
                    }
                    result["ok"] = true; result["message"] = "Windows 已接受操作请求";
                } catch { result["ok"] = false; result["message"] = "操作未执行或未完整执行，请检查授权、锁屏、按键占用或操作范围"; }
                if (action != "move") Send(result);
                return;
            }
            if (type == "listener") {
                lock (Gate) {
                    if (!Active(expected, token)) return;
                    if (!UsbProtocol.Flag(message, "enabled")) { CancelReplies("手机通知访问已撤销；不会自动重发"); Notifications.Clear(); SetState("USB 已连接；手机通知访问未授权或已撤销"); }
                    else SetState("USB 已连接；手机通知访问已授权");
                }
                return;
            }
            lock (Gate) {
                if (!Active(expected, token) || !settings.Notifications) return;
                switch (type) {
                    case "snapshot_begin": Notifications.BeginSnapshot(); break;
                    case "snapshot_end": Notifications.EndSnapshot(); break;
                    case "notification": Notifications.Upsert(message); break;
                    case "removed": Notifications.Remove(UsbProtocol.Text(message, "key", 1024)); break;
                }
            }
        }
        internal static void ShowDialog() { using (var dialog = new CooperationDialog()) dialog.ShowDialog(); }
    }

    internal sealed class CooperationDialog : Form
    {
        private readonly Label status = new Label { AutoSize = false, Height = 45, Dock = DockStyle.Top };
        private readonly CheckBox notifications = new CheckBox { Text = "允许手机通知同步", AutoSize = true };
        private readonly CheckBox reply = new CheckBox { Text = "允许电脑快速回复", AutoSize = true };
        private readonly TextBox replyText = new TextBox { Dock = DockStyle.Fill, Multiline = true, MaxLength = 2000, ScrollBars = ScrollBars.Vertical };
        private readonly Button sendReply = new Button { Text = "发送回复", Dock = DockStyle.Right, Width = 100 };
        private readonly Label replyStatus = new Label { Text = "选择支持回复的通知，再输入内容并点击发送。", Dock = DockStyle.Bottom, Height = 28 };
        private bool sending;
        private readonly CheckBox control = new CheckBox { Text = "允许手机控制电脑", AutoSize = true };
        private readonly CheckBox allowLock = new CheckBox { Text = "另行允许锁屏", AutoSize = true };
        private readonly CheckBox files = new CheckBox { Text = "允许手机端传输文件", AutoSize = true };
        private readonly Button offerFile = new Button { Text = "共享一个文件给手机…", AutoSize = true };
        private readonly Button cancelFile = new Button { Text = "取消传输 / 撤回", AutoSize = true };
        private readonly Label fileStatus = new Label { AutoEllipsis = true, Width = 735, Height = 21 };
        private bool changingFiles;
        private readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        private bool busy;
        internal CooperationDialog()
        {
            Text = "USB 双向协作"; Width = 860; Height = 640; MinimumSize = new Size(780, 580); StartPosition = FormStartPosition.CenterScreen;
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 192, Padding = new Padding(8) };
            var pair = new Button { Text = "配对 USB 手机", AutoSize = true };
            pair.Click += async (s,e) => {
                if (busy) return;
                if (Cooperation.Settings.Serial.Length > 0 && MessageBox.Show(this, "重新配对会撤销原电脑配对，并关闭所有协作权限。继续？", "重新配对", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                busy = true; pair.Enabled = false;
                try { await Task.Run(() => Cooperation.Pair()); notifications.Checked = reply.Checked = control.Checked = allowLock.Checked = files.Checked = false; }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "配对", MessageBoxButtons.OK, MessageBoxIcon.Information); }
                finally { busy = false; pair.Enabled = true; RefreshState(); }
            };
            var pause = new Button { Text = "暂停／恢复", AutoSize = true };
            pause.Click += async (s,e) => { if (busy) return; busy = true; try { await Task.Run(() => Cooperation.Enable(!Cooperation.Settings.Enabled)); } catch (Exception ex) { MessageBox.Show(this, ex.Message); } finally { busy = false; RefreshState(); } };
            var forget = new Button { Text = "撤销配对", AutoSize = true };
            forget.Click += async (s,e) => {
                if (busy || MessageBox.Show(this, "撤销这台电脑的协作配对？不会影响原有音视频和文件功能。", "撤销配对", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                busy = true; try { await Task.Run(() => Cooperation.Forget()); notifications.Checked = reply.Checked = control.Checked = allowLock.Checked = files.Checked = false; } catch (Exception ex) { MessageBox.Show(this, ex.Message); } finally { busy = false; RefreshState(); }
            };
            notifications.Checked = Cooperation.Settings.Notifications; reply.Checked = Cooperation.Settings.Reply;
            control.Checked = Cooperation.Settings.Control; allowLock.Checked = Cooperation.Settings.Lock;
            notifications.CheckedChanged += (s,e) => { if (!notifications.Checked) reply.Checked = false; SavePermissions(); };
            reply.CheckedChanged += (s,e) => SavePermissions();
            control.CheckedChanged += (s,e) => {
                if (busy) return;
                if (control.Checked && MessageBox.Show(this, "允许已配对手机操作当前电脑的键鼠、音量和媒体？输入会发送给当前前台窗口。", "控制授权", MessageBoxButtons.OKCancel) != DialogResult.OK) { control.Checked = false; return; }
                if (!control.Checked) allowLock.Checked = false;
                SavePermissions();
            };
            allowLock.CheckedChanged += (s,e) => SavePermissions();
            files.Checked = Cooperation.Settings.Files;
            files.CheckedChanged += async (s,e) => {
                if (busy || changingFiles) return;
                bool enabled = files.Checked;
                changingFiles = true; RefreshState();
                try { await Task.Run(() => Cooperation.SetFilePermission(enabled)); }
                catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message, "文件权限"); }
                finally { changingFiles = false; if (!IsDisposed) RefreshState(); }
            };
            offerFile.Click += async (s,e) => {
                var session = Cooperation.Files;
                if (session == null || !session.CanOffer) return;
                using (var picker = new OpenFileDialog { Title = "选择要共享给已配对手机的文件", CheckFileExists = true }) {
                    if (picker.ShowDialog(this) != DialogResult.OK) return;
                    string selected = picker.FileName;
                    try { await Task.Run(() => session.Offer(selected)); }
                    catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message, "共享文件"); }
                    if (!IsDisposed) RefreshState();
                }
            };
            cancelFile.Click += async (s,e) => {
                var session = Cooperation.Files;
                if (session != null) await Task.Run(() => session.Cancel());
                if (!IsDisposed) RefreshState();
            };
            var openReceived = new Button { Text = "打开接收目录", AutoSize = true };
            openReceived.Click += (s,e) => {
                try {
                    Directory.CreateDirectory(UsbFiles.ReceiveDirectory);
                    Process.Start("explorer.exe", Transfer.Arg(UsbFiles.ReceiveDirectory));
                } catch (Exception ex) { MessageBox.Show(this, ex.Message, "接收目录"); }
            };
            var tether = new Button { Text = "启用 USB 网络共享", AutoSize = true };
            tether.Click += async (s,e) => {
                tether.Enabled = false;
                try { await Program.RunUsbTetherAction(this, true); }
                finally { if (!IsDisposed) tether.Enabled = true; }
            };
            top.Controls.AddRange(new Control[] { pair, pause, forget, tether }); top.SetFlowBreak(tether, true);
            top.Controls.AddRange(new Control[] { notifications, reply }); top.SetFlowBreak(reply, true);
            top.Controls.AddRange(new Control[] { control, allowLock }); top.SetFlowBreak(allowLock, true);
            top.Controls.AddRange(new Control[] { files, offerFile, cancelFile, openReceived });
            top.SetFlowBreak(openReceived, true);
            top.Controls.Add(fileStatus); top.SetFlowBreak(fileStatus, true);
            var hint = new Label { Text = "先安装 Android 配套 APK，在手机确认配对、启动协作并授权通知访问。双击下方通知可投屏打开应用。", AutoSize = true, MaximumSize = new Size(740, 0) };
            top.Controls.Add(hint);
            list.Columns.Add("应用", 150); list.Columns.Add("标题", 230); list.Columns.Add("内容", 270); list.Columns.Add("时间", 90);
            var replyPanel = new GroupBox { Text = "通知快速回复 · Android RemoteInput", Dock = DockStyle.Bottom, Height = 115, Padding = new Padding(8, 20, 8, 5) };
            replyPanel.Controls.Add(replyText); replyPanel.Controls.Add(sendReply); replyPanel.Controls.Add(replyStatus);
            list.ItemActivate += async (s,e) => {
                if (list.SelectedItems.Count != 1) return;
                var row = (PhoneNotification)list.SelectedItems[0].Tag;
                var result = await NoticeActivation.OpenAsync(row.OpenId);
                if (!IsDisposed && result.StartsWith("ERR")) MessageBox.Show(this, result, "打开手机应用");
            };
            list.SelectedIndexChanged += (s,e) => RefreshReply(); replyText.TextChanged += (s,e) => RefreshReply();
            sendReply.Click += async (s,e) => {
                if (sending || list.SelectedItems.Count != 1) return;
                var selected = (PhoneNotification)list.SelectedItems[0].Tag;
                string text = replyText.Text;
                sending = true; RefreshReply(); replyStatus.Text = "正在等待 Android 确认…";
                string result = await Cooperation.ReplyAsync(selected.Key, selected.Time, text);
                if (IsDisposed) return;
                sending = false; replyStatus.Text = result; RefreshReply();
            };
            Controls.Add(list); Controls.Add(replyPanel); Controls.Add(top); Controls.Add(status);
            timer.Tick += (s,e) => RefreshState(); timer.Start(); RefreshState();
            FormClosed += (s,e) => timer.Dispose();
        }
        private long lastRevision = -1;
        private void SavePermissions()
        {
            if (busy) return;
            try { Cooperation.Permissions(notifications.Checked, control.Checked, reply.Checked, allowLock.Checked);
                RefreshReply(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }
        private void RefreshReply()
        {
            var config = Cooperation.Settings;
            var selected = list.SelectedItems.Count == 1 ? (PhoneNotification)list.SelectedItems[0].Tag : null;
            sendReply.Enabled = !sending && config.Enabled && config.Notifications && config.Reply && selected != null && Cooperation.Notifications.CanReply(selected.Key, selected.Time) && Cooperation.ValidReplyText(replyText.Text);
        }
        private void RefreshState()
        {
            status.Text = "  " + Cooperation.State;
            bool paired = Cooperation.Settings.Serial.Length > 0;
            notifications.Enabled = control.Enabled = paired && !busy;
            reply.Enabled = paired && notifications.Checked && !busy;
            allowLock.Enabled = paired && control.Checked && !busy;
            files.Enabled = paired && !busy && !changingFiles;
            var transfer = Cooperation.Files;
            offerFile.Enabled = !busy && !changingFiles && transfer != null && transfer.CanOffer;
            cancelFile.Enabled = !busy && !changingFiles && transfer != null && transfer.HasWork;
            fileStatus.Text = transfer != null ? transfer.Status : "手机文件：等待已配对设备连接，请使用支持文件传输的手机端";
            RefreshReply();
            // Read before snapshot: a concurrent update may cause one redundant refresh, never a missed one.
            long revision = Cooperation.Notifications.Revision;
            if (revision == lastRevision) return;
            var rows = Cooperation.Notifications.Snapshot(); lastRevision = revision;
            var selected = list.SelectedItems.Count == 1 ? (PhoneNotification)list.SelectedItems[0].Tag : null;
            list.BeginUpdate(); list.Items.Clear();
            foreach (var row in rows) {
                var item = new ListViewItem(new[] { row.App, row.Title, row.Text, row.TimeText }) { Tag = row };
                list.Items.Add(item); item.Selected = selected != null && row.Key == selected.Key && row.Time == selected.Time;
            }
            list.EndUpdate();
            if (selected != null && list.SelectedItems.Count == 0 && !sending) replyStatus.Text = "所选通知已更新或移除；请重新选择后发送。";
            RefreshReply();
        }
    }
}
