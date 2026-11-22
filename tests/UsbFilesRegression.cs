using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PhoneAudioTray
{
    internal static class UsbFilesRegression
    {
        private const string Id = "4489bb69080e40938d6a49cc12351f57";
        private static int checks;
        private static void Check(bool passed, string name)
        {
            if (!passed) throw new Exception(name);
            checks++;
        }

        private static Dictionary<string, object> Frame(string type, string id = Id)
        {
            var frame = UsbProtocol.Message(type); frame["id"] = id; return frame;
        }

        private static Dictionary<string, object> Begin(string name, long size)
        {
            var frame = Frame("file_begin"); frame["name"] = name; frame["size"] = size; return frame;
        }

        private static Dictionary<string, object> Chunk(byte[] bytes)
        {
            var frame = Frame("file_chunk"); frame["data"] = Convert.ToBase64String(bytes); return frame;
        }

        public static int Main()
        {
            string dir = Path.Combine(Path.GetTempPath(), "Transmit-usb-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var frames = new List<Dictionary<string, object>>();
            try {
                using (var finished = new ManualResetEventSlim())
                using (var files = new UsbFiles(dir, f => {
                    lock (frames) frames.Add(new Dictionary<string, object>(f));
                    if (UsbProtocol.Text(f, "type", 32) == "file_end") finished.Set();
                    return true;
                })) {
                    foreach (byte value in new byte[] { 0xff, 0xfb, 0xef, 0xbe }) {
                        byte[] block = Enumerable.Repeat(value, UsbFiles.ChunkBytes).ToArray();
                        using (var wire = new MemoryStream()) {
                            UsbProtocol.Write(wire, Chunk(block));
                            wire.Position = 0;
                            var decoded = UsbProtocol.Read(wire);
                            Check(block.SequenceEqual(Convert.FromBase64String((string)decoded["data"])), "full-size block fits the framed JSON limit");
                        }
                    }
                    files.Handle(Begin("not-allowed.txt", 0));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok") && Directory.GetFiles(dir).Length == 0, "requires opt-in");
                    files.SetEnabled(true);
                    files.Handle(Begin("../outside.txt", 0));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok"), "rejects paths rather than using attacker-supplied directory");
                    files.Handle(Begin("COM¹.txt", 0));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok"), "rejects Windows special device names");
                    byte[] bytes = Enumerable.Range(0, 50000).Select(i => (byte)(i % 251)).ToArray();
                    const string name = "照片 日本語 😀.bin";
                    files.Handle(Begin(name, bytes.Length));
                    Check(UsbProtocol.Flag(frames.Last(), "ok") && !File.Exists(Path.Combine(dir, name)), "final filename only published after complete transfer");
                    files.Handle(Chunk(bytes.Take(32768).ToArray()));
                    files.Handle(Chunk(bytes.Skip(32768).ToArray()));
                    files.Handle(Frame("file_end"));
                    Check(UsbProtocol.Flag(frames.Last(), "ok") && bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(dir, name))), "Unicode filename and binary content preserved");
                    files.Handle(Begin(name, 0));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok"), "never overwrites the same name");
                    files.Handle(Begin("short.bin", 10));
                    files.Handle(Chunk(new byte[] { 1, 2 }));
                    files.Handle(Frame("file_end"));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok") && Directory.GetFiles(dir).Length == 1, "truncated transfer is discarded");
                    files.Handle(Begin("too-large.bin", 3));
                    files.Handle(Chunk(new byte[4]));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok") && Directory.GetFiles(dir).Length == 1, "rejects more than the declared length");
                    files.Handle(Begin("cancel.bin", 1));
                    files.SetEnabled(false);
                    files.Handle(Frame("file_end"));
                    Check(Directory.GetFiles(dir).Length == 1, "revoking permission discards incomplete transfers");
                    files.SetEnabled(true);
                    files.Handle(Frame("file_get"));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok"), "unoffered ID cannot fetch a file");
                    files.Offer(Path.Combine(dir, name));
                    var offer = frames.Last();
                    string offerId = UsbProtocol.Text(offer, "id", 32);
                    Check(offerId.Length == 32 && (long)offer["size"] == bytes.Length && (string)offer["name"] == name, "offer contains opaque ID and leaf metadata only");
                    files.Handle(Frame("file_get", offerId));
                    Check(finished.Wait(5000), "download streamed through its end frame");
                    Check(frames.Where(f => (string)f["type"] == "file_chunk" && (string)f["id"] == offerId)
                        .SelectMany(f => Convert.FromBase64String((string)f["data"])).SequenceEqual(bytes), "download chunks preserve exact bytes");
                    var done = Frame("file_result", offerId); done["ok"] = true; files.Handle(done);
                    files.Handle(Frame("file_get", offerId));
                    Check(!UsbProtocol.Flag(frames.Last(), "ok"), "offer is consumed once");
                }
                Console.WriteLine("PASS UsbFilesRegression " + checks + " checks"); return 0;
            } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally {
                foreach (var path in Directory.GetFiles(dir)) File.Delete(path);
                Directory.Delete(dir);
            }
        }
    }
}
