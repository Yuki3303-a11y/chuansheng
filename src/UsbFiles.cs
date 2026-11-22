using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PhoneAudioTray
{
    // A single authenticated USB session owns its offers, open file and partial download.
    internal sealed class UsbFiles : IDisposable
    {
        internal const int ChunkBytes = 32768;
        private const long DiskReserve = 64L * 1024 * 1024;
        internal static readonly string ReceiveDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "手机文件");
        private static readonly Regex IdPattern = new Regex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
        private static readonly Regex DeviceName = new Regex(@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private sealed class Item
        {
            public string Id, Name, Temp, Target;
            public FileStream Stream;
            public long Length, Count;
            public bool WaitingForResult;
            public readonly Stopwatch Idle = Stopwatch.StartNew();
        }

        private readonly object gate = new object();
        private readonly string directory;
        private readonly Func<IDictionary<string, object>, bool> send;
        private bool enabled, closed;
        private Item offer, receiving, sending;
        private string status = "尚无传输";

        internal UsbFiles(string directory, Func<IDictionary<string, object>, bool> send)
        {
            this.directory = Path.GetFullPath(directory);
            this.send = send;
        }

        internal string Status
        {
            get {
                lock (gate) {
                    var active = receiving ?? sending;
                    if (active != null) return status + " · " + active.Count.ToString("N0") + " / " + active.Length.ToString("N0") + " 字节";
                    return offer == null ? status : "手机可领取：" + offer.Name;
                }
            }
        }

        internal bool CanOffer { get { lock (gate) return enabled && !closed && receiving == null && sending == null; } }
        internal bool HasWork { get { lock (gate) return offer != null || sending != null || receiving != null; } }

        internal void SetEnabled(bool value)
        {
            lock (gate) {
                if (closed) return;
                enabled = value;
                if (!value) Clear("手机端文件传输已停用");
                else if (status == "手机端文件传输已停用") status = "尚无传输";
            }
        }

        internal void Offer(string path)
        {
            string name = ValidName(Path.GetFileName(path));
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkBytes, FileOptions.SequentialScan);
            try {
                lock (gate) {
                    if (!CanOffer) throw new InvalidOperationException("未连接支持文件传输的手机，或有传输正在进行。");
                    Discard(offer);
                    offer = new Item { Id = Guid.NewGuid().ToString("N"), Name = name, Length = stream.Length, Stream = stream };
                    stream = null; // The USB session now owns the stream.
                }
            } finally { if (stream != null) stream.Dispose(); }
            PublishOffer();
        }

        internal void Cancel()
        {
            string id;
            lock (gate) {
                var active = receiving ?? sending;
                id = active == null ? null : active.Id;
                Clear("已取消文件传输或撤回共享");
            }
            if (id != null) send(Frame("file_cancel", id));
            PublishOffer();
        }

        internal void Expire()
        {
            string expired = null;
            bool offerExpired = false;
            lock (gate) {
                if (offer != null && offer.Idle.ElapsedMilliseconds > 600000) {
                    Discard(offer); offer = null;
                    status = "共享文件已过期";
                    offerExpired = true;
                }
                var active = receiving ?? sending;
                if (active != null && active.Idle.ElapsedMilliseconds > 45000) {
                    expired = active.Id;
                    Discard(active);
                    receiving = sending = null;
                    status = "传输超时，未完成";
                }
            }
            if (expired != null) send(Frame("file_cancel", expired));
            if (offerExpired) PublishOffer();
        }

        internal void Handle(IDictionary<string, object> message)
        {
            string type = UsbProtocol.Text(message, "type", 32);
            if (type == "file_query") { PublishOffer(); return; }
            string id = UsbProtocol.Text(message, "id", 32);
            if (!IdPattern.IsMatch(id)) return;
            switch (type) {
                case "file_begin": BeginReceive(id, message); break;
                case "file_chunk": ReceiveChunk(id, message); break;
                case "file_end": FinishReceive(id); break;
                case "file_get": BeginSend(id); break;
                case "file_result": FinishSend(id, UsbProtocol.Flag(message, "ok")); break;
                case "file_cancel": CancelItem(id); break;
            }
        }

        private static Dictionary<string, object> Frame(string type, string id)
        {
            var result = UsbProtocol.Message(type); result["id"] = id; return result;
        }

        private static Dictionary<string, object> Metadata(string type, Item item)
        {
            var result = Frame(type, item == null ? "" : item.Id);
            result["name"] = item == null ? "" : item.Name;
            result["size"] = item == null ? 0L : item.Length;
            return result;
        }

        private void PublishOffer()
        {
            Dictionary<string, object> frame;
            lock (gate) frame = Metadata("file_offer", enabled && !closed ? offer : null);
            send(frame);
        }

        private void Result(string type, string id, bool ok, string message)
        {
            var frame = Frame(type, id);
            frame["ok"] = ok; frame["message"] = message;
            send(frame);
        }

        private static string ValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal)
                || DeviceName.IsMatch(name.Split('.')[0].TrimEnd(' ')))
                throw new InvalidDataException("文件名不适用于 Windows。");
            return name;
        }

        private static long FileLength(IDictionary<string, object> message)
        {
            object value;
            long size;
            if (!message.TryGetValue("size", out value) || (!(value is int) && !(value is long))
                || (size = Convert.ToInt64(value, CultureInfo.InvariantCulture)) < 0)
                throw new InvalidDataException("文件大小无效。");
            return size;
        }

        private void BeginReceive(string id, IDictionary<string, object> message)
        {
            string error = null;
            lock (gate) {
                if (!enabled || closed) error = "电脑尚未允许手机传输文件";
                else if (receiving != null || sending != null) error = "已有文件传输正在进行";
                else {
                    try {
                        string name = ValidName(UsbProtocol.Text(message, "name", 255));
                        long size = FileLength(message);
                        Directory.CreateDirectory(directory);
                        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("接收目录为重解析点");
                        string target = Path.Combine(directory, name);
                        if (File.Exists(target) || Directory.Exists(target)) error = "电脑上已有同名文件";
                        else if (size > Math.Max(0, new DriveInfo(Path.GetPathRoot(directory)).AvailableFreeSpace - DiskReserve)) error = "电脑磁盘空间不足";
                        else {
                            string temp = Path.Combine(directory, ".transmit-" + Guid.NewGuid().ToString("N") + ".partial");
                            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, ChunkBytes, FileOptions.SequentialScan);
                            receiving = new Item { Id = id, Name = name, Length = size, Target = target, Temp = temp, Stream = stream };
                            status = "正在接收：" + name;
                        }
                    } catch (InvalidDataException) { error = "文件名或大小无效"; }
                    catch (IOException) { error = "无法写入电脑接收目录"; }
                    catch (UnauthorizedAccessException) { error = "电脑接收目录不可写"; }
                }
            }
            Result("file_ack", id, error == null, error ?? "可以发送");
        }

        private void ReceiveChunk(string id, IDictionary<string, object> message)
        {
            bool failed = false;
            lock (gate) {
                var item = receiving;
                if (!enabled || item == null || item.Id != id) return;
                try {
                    var encoded = UsbProtocol.Text(message, "data", ((ChunkBytes + 2) / 3) * 4);
                    byte[] bytes = Convert.FromBase64String(encoded);
                    if (bytes.Length == 0 || bytes.Length > ChunkBytes || bytes.Length > item.Length - item.Count)
                        throw new InvalidDataException("文件分块无效");
                    item.Stream.Write(bytes, 0, bytes.Length);
                    item.Count += bytes.Length;
                    item.Idle.Restart();
                } catch (Exception error) {
                    if (!(error is IOException) && !(error is InvalidDataException) && !(error is FormatException)
                        && !(error is UnauthorizedAccessException)) throw;
                    Discard(item); receiving = null;
                    status = "接收失败，未保存文件"; failed = true;
                }
            }
            if (failed) Result("file_result", id, false, "分块无效或写入失败");
        }

        private void FinishReceive(string id)
        {
            bool ok = false;
            lock (gate) {
                var item = receiving;
                if (!enabled || item == null || item.Id != id) return;
                try {
                    if (item.Length == item.Count) {
                        item.Stream.Flush();
                        item.Stream.Dispose();
                        File.Move(item.Temp, item.Target);
                        ok = true;
                    }
                } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                finally { Discard(item); receiving = null; }
                status = ok ? "已保存：" + item.Name : "接收失败，未保存文件";
            }
            Result("file_result", id, ok, ok ? "文件已保存到电脑" : "文件不完整或同名文件已存在");
        }

        private void BeginSend(string id)
        {
            Item item = null;
            lock (gate) {
                if (CanOffer && offer != null && offer.Id == id) {
                    item = offer;
                    offer = null; sending = item;
                    status = "正在发送：" + item.Name;
                    item.Idle.Restart();
                }
            }
            if (item == null) { Result("file_result", id, false, "共享已撤回、过期或有其他文件正在传输"); return; }
            Task.Run(() => StreamFile(item));
        }

        private void StreamFile(Item item)
        {
            try {
                if (!send(Metadata("file_begin", item))) throw new IOException();
                var buffer = new byte[ChunkBytes];
                while (true) {
                    int count;
                    lock (gate) {
                        if (sending != item || !enabled) return;
                        count = item.Stream.Read(buffer, 0, buffer.Length);
                        if (count == 0) {
                            if (item.Count != item.Length) throw new IOException("共享源文件长度改变");
                            item.WaitingForResult = true;
                            item.Idle.Restart();
                            break;
                        }
                        if (count > item.Length - item.Count) throw new IOException("共享源文件长度改变");
                        item.Count += count;
                        item.Idle.Restart();
                    }
                    var chunk = Frame("file_chunk", item.Id);
                    chunk["data"] = Convert.ToBase64String(buffer, 0, count);
                    if (!send(chunk)) throw new IOException();
                }
                if (!send(Frame("file_end", item.Id))) throw new IOException();
            } catch (IOException) { FailSend(item); }
            catch (UnauthorizedAccessException) { FailSend(item); }
        }

        private void FailSend(Item item)
        {
            lock (gate) {
                if (sending != item) return;
                Discard(item); sending = null;
                status = "向手机发送失败";
            }
            Result("file_result", item.Id, false, "电脑读取文件失败或 USB 已断开");
        }

        private void FinishSend(string id, bool ok)
        {
            lock (gate) {
                var item = sending;
                if (item == null || item.Id != id || (ok && !item.WaitingForResult)) return;
                Discard(item); sending = null;
                status = ok ? "手机已保存：" + item.Name : "手机未能保存文件";
            }
        }

        private void CancelItem(string id)
        {
            lock (gate) {
                var active = receiving ?? sending;
                if (active == null || active.Id != id) return;
                Discard(active); receiving = sending = null;
                status = "手机取消了文件传输";
            }
        }

        private static void Discard(Item item)
        {
            if (item == null) return;
            try { item.Stream.Dispose(); } catch (IOException) { }
            if (item.Temp != null) {
                try { File.Delete(item.Temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private void Clear(string message)
        {
            Discard(receiving); Discard(sending); Discard(offer);
            receiving = sending = offer = null;
            status = message;
        }

        public void Dispose()
        {
            lock (gate) { enabled = false; closed = true; Clear("USB 已断开"); }
        }
    }
}
