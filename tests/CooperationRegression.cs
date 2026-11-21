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
                var events = new List<string>(); var mirror = new PhoneNotifications();
                mirror.Sink = (action,n,silent) => events.Add(action + ":" + (n == null ? "" : n.Key) + ":" + silent);
                mirror.Upsert(Notification("one", "first")); mirror.Upsert(Notification("one", "first"));
                Check(events.Count == 1 && mirror.Snapshot().Length == 1, "deduplicate same notification");
                mirror.Upsert(Notification("one", "updated"));
                Check(events.Count == 2 && events[1] == "upsert:one:True" && mirror.Snapshot()[0].Text == "updated", "replace updates silently");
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
                var xml = new XmlDocument(); xml.LoadXml(PhoneToast.Xml(notice));
                Check(xml.SelectNodes("//text").Count == 3 && xml.InnerText.Contains("<script>"), "toast treats content as escaped data and strips invalid XML");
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
                } finally { listener.Stop(); }
                Console.WriteLine("PASS CooperationRegression " + checks + " checks; no device or notification-center access"); return 0;
            } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
