using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
namespace PhoneAudioTray {
    internal static class CooperationRegression {
        private static int checks;
        private static void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
        private static void Reject(Action action, string name) { try { action(); } catch { checks++; return; } throw new Exception("Accepted " + name); }
        private static Dictionary<string, object> Notification(string key, string text) {
            return new Dictionary<string, object> { { "type", "notification" }, { "key", key }, { "package", "test.app" }, { "app", "合成测试" }, { "title", "通知标题" }, { "text", text }, { "time", 1700000000000L }, { "reply", false } };
        }
        [STAThread]
        public static int Main() {
            try {
                using (var stream = new MemoryStream()) {
                    UsbProtocol.Write(stream, Notification("a", "日本語与中文 😀")); stream.Position = 0;
                    Check(UsbProtocol.Text(UsbProtocol.Read(stream), "text", 4000) == "日本語与中文 😀", "UTF-8 frame roundtrip");
                }
                Reject(() => UsbProtocol.Read(new MemoryStream(new byte[] { 0,1,0,1 })), "oversize frame without allocating body");
                Reject(() => UsbProtocol.Read(new MemoryStream(new byte[] { 0,0,0,0 })), "zero frame");
                Reject(() => UsbProtocol.Read(new MemoryStream(new byte[] { 0,0,0,3,123 })), "truncated frame");
                Reject(() => UsbProtocol.Read(new MemoryStream(new byte[] { 0,0,0,2,0xc3,0x28 })), "invalid UTF-8");
                var secret = new string('0',64); var server = new string('1',64); var client = new string('2',64);
                string proof = UsbProtocol.Proof(secret, "phone", server, client);
                Check(proof == "8423ca5d4d1ee918d073e0fbbca0be8b0366ebe4b8d79fc2c948100cf6866d31", "cross-platform HMAC vector");
                Check(!UsbProtocol.Equal(proof, UsbProtocol.Proof(secret, "pc", server, client)), "mutual authentication role separation");
                Check(!UsbProtocol.Equal(proof, UsbProtocol.Proof(secret, "phone", new string('3',64), client)), "old proof cannot authenticate new session");
                Check(!UsbProtocol.Equal(proof, proof.Substring(1)) && UsbProtocol.Equal(proof, proof), "fixed-size comparison");
                Reject(() => UsbProtocol.Token(new string('g',64)), "invalid token hex");
                Reject(() => UsbProtocol.Proof(secret,"phone","bad",client), "invalid nonce");
                Check(!Cooperation.ValidSerial("127.0.0.1:5555") && !Cooperation.ValidSerial("emulator-5554") && !Cooperation.ValidSerial("x --evil") && Cooperation.ValidSerial("synthetic-USB_1"), "USB identity syntax");
                Check(Cooperation.ReverseHostPort("UsbFfs tcp:39871 tcp:12345\r\n") == 12345, "exact reverse mapping parser");
                Check(Cooperation.ReverseHostPort("UsbFfs tcp:139871 tcp:12345") == 0, "reverse mapping does not match suffix");
                Check(Cooperation.ReverseHostPort("UsbFfs tcp:39871 tcp:12345 extra") == -1 && Cooperation.ReverseHostPort("UsbFfs tcp:39871 localabstract:other") == -1, "unknown reverse mapping rejected");
                Check(Cooperation.ReverseHostPort("UsbFfs tcp:39871 tcp:12345\nUsbFfs tcp:39871 tcp:12346") == -1, "ambiguous mapping rejected");
                Check(Cooperation.ValidReplyText("中文 😀") && Cooperation.ValidReplyText(new string('a',2000)), "valid reply boundary");
                Check(!Cooperation.ValidReplyText(new string('a',2001)) && !Cooperation.ValidReplyText("\ud800") && !Cooperation.ValidReplyText("\udc00") && !Cooperation.ValidReplyText("a\0b") && !Cooperation.ValidReplyText(" "), "reject invalid reply text");
                var events = new List<string>(); var mirror = new PhoneNotifications();
                mirror.Sink = (action,n,silent) => events.Add(action + ":" + (n == null ? "" : n.Key) + ":" + silent);
                mirror.Upsert(Notification("one", "first")); mirror.Upsert(Notification("one", "first"));
                Check(events.Count == 1 && mirror.Snapshot().Length == 1, "deduplicate same notification");
                mirror.Upsert(Notification("one", "updated"));
                Check(events.Count == 2 && events[1] == "upsert:one:True" && mirror.Snapshot()[0].Text == "updated", "replace updates silently");
                var incoming = Notification("one", "next message in the same conversation");
                incoming["time"] = 1700000001000L;
                mirror.Upsert(incoming);
                Check(events.Last() == "upsert:one:False" && mirror.Snapshot().Length == 1, "new message on a reused key requests a banner without duplicating the entry");
                incoming["time"] = 1700000002000L;
                mirror.Upsert(incoming);
                Check(events.Last() == "upsert:one:True", "timestamp-only repost stays silent");
                var quiet = Notification("summary", "notification group summary"); quiet["quiet"] = true;
                mirror.Upsert(quiet);
                Check(events.Last() == "upsert:summary:True", "summary or ongoing notification does not request a banner");
                mirror.Upsert(Notification("old", "stale")); mirror.BeginSnapshot(); mirror.Upsert(Notification("new", "current")); mirror.EndSnapshot();
                Check(mirror.Snapshot().Length == 1 && mirror.Snapshot()[0].Key == "new" && events.Contains("remove:old:True") && events.Contains("upsert:new:True"), "snapshot reconciliation removes stale entries silently");
                mirror.Remove("new"); Check(mirror.Snapshot().Length == 0, "real removals clear mirror");
                Reject(() => mirror.EndSnapshot(), "unexpected snapshot end");
                var invalid = Notification("bad", "x"); invalid["text"] = new string('x',4001);
                Reject(() => mirror.Upsert(invalid), "oversize notification");
                invalid = Notification("bad", "x"); invalid["time"] = -1L; Reject(() => mirror.Upsert(invalid), "invalid timestamp");
                for (int i=0;i<510;i++) mirror.Upsert(Notification(i.ToString(), "bounded"));
                Check(mirror.Snapshot().Length == 500, "bounded in-memory notification history");
                mirror.Clear(); Check(mirror.Snapshot().Length == 0 && events.Last() == "clear::True", "permission revocation clears owned notifications");
                mirror.BeginSnapshot();
                for (int i=0;i<500;i++) mirror.Upsert(Notification(i.ToString(), "snapshot"));
                Reject(() => mirror.Upsert(Notification("overflow", "snapshot")), "unbounded snapshot identity set");
                mirror.Clear();
                var notice = PhoneNotification.Parse(Notification("script-key", "<script> '& \" 😀\u0001"));
                notice.Time = 1700000000123L;
                var xml = new XmlDocument(); xml.LoadXml(PhoneToast.Xml(notice));
                Check(xml.DocumentElement.GetAttribute("displayTimestamp") == "2023-11-14T22:13:20Z", "Windows shell timestamp omits incompatible fractional seconds");
                Check(xml.DocumentElement.GetAttribute("activationType") == "foreground", "phone toast must activate in Windows");
                string token = NoticeActivation.Parse(xml.DocumentElement.GetAttribute("launch"));
                Check(token == notice.OpenId && NoticeActivation.Parse(token + "?cmd=x") == null, "only exact notice tokens are accepted");
                Check(NoticeActivation.LaunchArgs("0|com.example.app|42|tag|1000", "com.example.app").Contains("--user 0"), "launch the source profile");
                Check(NoticeActivation.LaunchArgs("999|com.example.app|2", "com.example.app").Contains("--user 999"), "cloned app profile");
                Check(NoticeActivation.LaunchArgs("0|evil|2", "com.ok") == null && NoticeActivation.LaunchArgs("0|a.b;id|4", "a.b;id") == null, "mismatched or malformed packages rejected");
                Check(NoticeActivation.Component("priority=0\ncom.example.app/.Main$Entry\n", "com.example.app") == "com.example.app/.Main$Entry", "launcher alias resolved without requiring category DEFAULT");
                Check(NoticeActivation.Component("other.app/.Fake\ncom.example.app/.Main;id", "com.example.app") == null, "invalid or foreign component rejected");
                Check(xml.SelectSingleNode("/toast/actions/action[@content='熄屏打开']").Attributes["arguments"].Value == notice.OpenId, "black-screen open button uses the active notification");
                notice.Reply = false;
                var controls = new XmlDocument(); controls.LoadXml(PhoneToast.Xml(notice));
                Check(controls.SelectNodes("/toast/actions/action").Count == 1, "no shortcut to reply without a phone reply action");
                notice.Reply = true; controls.LoadXml(PhoneToast.Xml(notice));
                Check(controls.SelectSingleNode("/toast/actions/action[@content='快捷回复']").Attributes["arguments"].Value == "reply-" + notice.OpenId, "reply button opens composer for this notice");
                var visual = xml.SelectNodes("/toast/visual/binding/text");
                Check(visual.Count == 2 && visual[0].InnerText == "合成测试 · 通知标题" && visual[1].InnerText == "<script> '& \" 😀", "toast shows source and title together, then the escaped body");
                Check(PhoneToast.Tag(notice.Key).Length == 16 && PhoneToast.Tag(notice.Key) == PhoneToast.Tag(notice.Key), "stable bounded toast identity");
                using (var entered = new ManualResetEventSlim()) using (var release = new ManualResetEventSlim()) {
                    var connection = new TcpClient();
                    typeof(Cooperation).GetField("client",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,connection);
                    typeof(Cooperation).GetField("authenticated",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,true);
                    var settings = (CooperationSettings)typeof(Cooperation).GetField("settings",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null); settings.Enabled=true;
                    Cooperation.Notifications.Sink = (action,item,silent) => { if (action == "upsert") { entered.Set(); release.Wait(3000); } };
                    Cooperation.UpdatePermissions(true,false,false,false);
                    var handle = typeof(Cooperation).GetMethod("Handle", BindingFlags.Static | BindingFlags.NonPublic);
                    var delivery = Task.Run(() => handle.Invoke(null, new object[] { Notification("race","synthetic"), connection, CancellationToken.None }));
                    Check(entered.Wait(2000), "concurrent delivery reached notification sink");
                    var revoke = Task.Run(() => Cooperation.UpdatePermissions(false,false,false,false));
                    release.Set(); Task.WaitAll(delivery,revoke);
                    Check(Cooperation.Notifications.Snapshot().Length == 0, "revocation serializes with inflight notification and leaves no content");
                    handle.Invoke(null,new object[] { Notification("late","synthetic"), connection, CancellationToken.None });
                    Check(Cooperation.Notifications.Snapshot().Length == 0, "post-revocation notification rejected");
                    Cooperation.Notifications.Sink = (action,item,silent) => {};
                    Cooperation.UpdatePermissions(true,false,false,false);
                    Cooperation.Notifications.Upsert(Notification("open","one"));
                    var live = Cooperation.Notifications.Snapshot().Single();
                    string serial;
                    Check(Cooperation.CurrentNotice(live.OpenId, out serial) == live, "active notice token resolves");
                    Cooperation.Notifications.Upsert(Notification("open","two"));
                    Check(Cooperation.CurrentNotice(live.OpenId, out serial) == null, "replaced toast cannot open the app");
                    live = Cooperation.Notifications.Snapshot().Single();
                    Cooperation.Notifications.Remove(live.Key);
                    Check(Cooperation.CurrentNotice(live.OpenId, out serial) == null, "removed toast cannot open the app");
                    var video = new Session { Serial = "device1", IsVideo = true };
                    Program.Sessions.Add(video);
                    try {
                        string error;
                        Check(Program.NotificationMirror("device1", out error) == video, "notice reuses an existing mirror");
                        Check(Program.NotificationMirror("device2", out error) == null && Program.Sessions.Count == 1, "notice preserves other device");
                    } finally { Program.Sessions.Remove(video); }
                    int injected=0;
                    typeof(Cooperation).GetField("controls",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,new RemoteControl(a=>injected++));
                    Cooperation.UpdatePermissions(true,true,false,true);
                    typeof(Cooperation).GetField("authenticated",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,false);
                    var controlMessage = UsbProtocol.Message("control"); controlMessage["action"]="lock"; controlMessage["id"]="stale";
                    handle.Invoke(null,new object[]{controlMessage,connection,CancellationToken.None});
                    Check(injected==0,"already received control cannot run after stop invalidates authentication");
                    typeof(Cooperation).GetField("authenticated",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,true);
                    using(var cancelled=new CancellationTokenSource()) { cancelled.Cancel(); handle.Invoke(null,new object[]{controlMessage,connection,cancelled.Token}); }
                    Check(injected==0,"canceled session rejects already received control");
                    Cooperation.UpdatePermissions(false,false,false,false);
                    typeof(Cooperation).GetField("authenticated",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,false);
                    connection.Close();
                }
                var listener = new TcpListener(IPAddress.Loopback,0); listener.Start();
                try {
                    var slow = Task.Run(() => { using (var peer=listener.AcceptTcpClient()) { var clock=Stopwatch.StartNew(); Reject(() => UsbProtocol.Read(peer.GetStream(),180), "slowloris total frame deadline"); return clock.ElapsedMilliseconds; } });
                    using (var peer = new TcpClient()) {
                        peer.Connect((IPEndPoint)listener.LocalEndpoint);
                        foreach (var part in new byte[] { 0,0,0,2,123,125 }) { try { peer.GetStream().WriteByte(part); } catch { break; } Thread.Sleep(70); }
                    }
                    Check(slow.Result < 700, "slow frames cannot extend read deadline per byte");
                    var serverTask = Task.Run(() => { using (var accepted=listener.AcceptTcpClient()) typeof(Cooperation).GetMethod("Authenticate",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[] { accepted,secret }); });
                    using (var peer=new TcpClient()) {
                        peer.Connect((IPEndPoint)listener.LocalEndpoint); var stream=peer.GetStream(); var challenge=UsbProtocol.Read(stream,2000);
                        string nonce=UsbProtocol.Text(challenge,"nonce",64); var auth=UsbProtocol.Message("auth"); auth["version"]=1; auth["nonce"]=client; auth["proof"]=UsbProtocol.Proof(secret,"phone",nonce,client); UsbProtocol.Write(stream,auth);
                        var ready=UsbProtocol.Read(stream,2000);
                        Check(UsbProtocol.Text(ready,"type",32)=="ready" && UsbProtocol.Equal(UsbProtocol.Text(ready,"proof",64),UsbProtocol.Proof(secret,"pc",nonce,client)),"real socket mutual authentication");
                        Check(!UsbProtocol.Flag(ready,"notifications") && !UsbProtocol.Flag(ready,"control"),"revoked permissions appear in authenticated ready");
                    }
                    serverTask.Wait();
                    using (var peer = new TcpClient()) {
                        peer.Connect((IPEndPoint)listener.LocalEndpoint);
                        using (var accepted = listener.AcceptTcpClient()) {
                            accepted.SendTimeout = 1000;
                            typeof(Cooperation).GetField("client",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,accepted);
                            typeof(Cooperation).GetField("authenticated",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,true);
                            Cooperation.Notifications.Sink = (a,item,silent) => { };
                            Cooperation.UpdatePermissions(true,false,true,false);
                            var n = Notification("reply-key", "synthetic"); n["reply"] = true; Cooperation.Notifications.Upsert(n);
                            var handle = typeof(Cooperation).GetMethod("Handle",BindingFlags.Static|BindingFlags.NonPublic);
                            Check(Cooperation.ReplyAsync("\ud800", 1700000000000L, "valid").Result.Contains("标识无效"), "invalid Unicode notification key rejected");
                            Check(Cooperation.ReplyAsync("reply-key", 1700000000000L, "\udc00").Result.Contains("有效回复"), "invalid Unicode reply refused before socket write");
                            Check(Cooperation.ReplyAsync("missing", 1700000000000L, "valid").Result.Contains("已失效"), "unknown notification cannot reply");
                            n["time"] = 1700000000001L; Cooperation.Notifications.Upsert(n);
                            Check(Cooperation.ReplyAsync("reply-key",1700000000000L,"stale").Result.Contains("已失效"), "notification update invalidates captured timestamp");
                            Cooperation.Notifications.Remove("reply-key"); Cooperation.Notifications.Upsert(n);
                            Check(Cooperation.ReplyAsync("reply-key",1700000000000L,"reused").Result.Contains("已失效"), "reused notification key cannot target replacement");
                            n["time"] = 1700000000000L; Cooperation.Notifications.Upsert(n);
                            var task = Cooperation.ReplyAsync("reply-key", 1700000000000L,"合成回复 😀");
                            var request = UsbProtocol.Read(peer.GetStream(),2000); string id = UsbProtocol.Text(request,"id",64);
                            Check(UsbProtocol.Text(request,"type",32)=="reply" && UsbProtocol.Text(request,"key",1024)=="reply-key" && id.Length==32 && Convert.ToInt64(request["time"])==1700000000000L, "reply frame binds key and unique request id");
                            var result = UsbProtocol.Message("result"); result["id"]=id; result["ok"]=true; result["message"]="accepted";
                            using (var stale = new TcpClient()) handle.Invoke(null,new object[]{result,stale,CancellationToken.None});
                            Check(!task.IsCompleted,"result from wrong client cannot settle reply");
                            handle.Invoke(null,new object[]{result,accepted,CancellationToken.None});
                            Check(task.Result.Contains("不代表消息已送达"),"reply success is acceptance, never delivery claim");
                            var next = Cooperation.ReplyAsync("reply-key", 1700000000000L,"second");
                            var nextRequest = UsbProtocol.Read(peer.GetStream(),2000);
                            Check(UsbProtocol.Text(nextRequest,"id",64)!=id,"reply IDs are unique");
                            Cooperation.UpdatePermissions(true,false,false,false);
                            Check(next.Result.Contains("撤销"),"permission revoke cancels pending reply");
                            Check(Cooperation.ReplyAsync("reply-key", 1700000000000L,"denied").Result.Contains("未获授权"),"reply permission independently enforced");
                            Cooperation.UpdatePermissions(true,false,true,false);
                            Cooperation.ReplyTimeoutMs=80;
                            var timeout = Cooperation.ReplyAsync("reply-key", 1700000000000L,"timeout"); UsbProtocol.Read(peer.GetStream(),2000);
                            Check(timeout.Result.Contains("超时"),"reply timeout resolves without resend");
                            Cooperation.ReplyTimeoutMs=15000;
                            var pending = new List<Task<string>>();
                            for(int i=0;i<4;i++) { pending.Add(Cooperation.ReplyAsync("reply-key", 1700000000000L,"bounded")); UsbProtocol.Read(peer.GetStream(),2000); }
                            Check(Cooperation.ReplyAsync("reply-key", 1700000000000L,"overflow").Result.Contains("过多"),"bounded pending reply count");
                            Cooperation.Stop();
                            Check(pending.All(t=>t.Result.Contains("会话已结束")),"stop settles all pending replies");
                            Check(Cooperation.ReplyAsync("reply-key", 1700000000000L,"offline").Result.Contains("连接已断开"),"disconnected reply rejected");
                            Cooperation.UpdatePermissions(false,false,true,false);
                            Check(!Cooperation.Settings.Reply,"reply permission requires notifications");
                        }
                    }
                } finally { listener.Stop(); }
                Cooperation.Notifications.Sink = (a,item,silent) => { };
                Cooperation.Notifications.Clear();
                for (int i=0;i<20;i++) Cooperation.Notifications.Upsert(Notification("long-"+i,new string('x',4000)));
                using (var dialog = new CooperationDialog()) {
                    var refresh = typeof(CooperationDialog).GetMethod("RefreshState",BindingFlags.Instance|BindingFlags.NonPublic);
                    refresh.Invoke(dialog,null);
                    var list = (System.Windows.Forms.ListView)typeof(CooperationDialog).GetField("list",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(dialog);
                    Check(list.Items.Count==20,"large valid notification collection refreshes without aggregate JSON limit");
                    long before=Cooperation.Notifications.Revision;
                    Cooperation.Notifications.Upsert(Notification("long-0",new string('x',4000)));
                    Check(Cooperation.Notifications.Revision==before,"deduplicated notification does not change revision");
                    Cooperation.Notifications.Remove("long-0"); refresh.Invoke(dialog,null);
                    Check(list.Items.Count==19 && Cooperation.Notifications.Revision>before,"removal revision refreshes notification list");
                    Cooperation.Notifications.Clear(); refresh.Invoke(dialog,null);
                    Check(list.Items.Count==0,"clear revision refreshes notification list");
                }
                Console.WriteLine("PASS CooperationRegression " + checks + " checks; no device or notification-center access"); return 0;
            } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
