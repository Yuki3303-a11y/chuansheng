using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace PhoneAudioTray
{
    internal static class UsbProtocol
    {
        internal const int Port = 39871, MaxFrame = 65536;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 16 }; }
        internal static Dictionary<string, object> Message(string type) { return new Dictionary<string, object> { { "type", type } }; }
        internal static string Text(IDictionary<string, object> value, string key, int limit, bool optional = false)
        {
            object raw;
            if (!value.TryGetValue(key, out raw) && optional) return "";
            var text = raw as string;
            if (text == null || text.Length > limit || text.IndexOf('\0') >= 0) throw new InvalidDataException("Invalid field: " + key);
            return text;
        }
        internal static bool Flag(IDictionary<string, object> value, string key)
        {
            object raw;
            return value.TryGetValue(key, out raw) && raw is bool && (bool)raw;
        }
        internal static Dictionary<string, object> Read(Stream stream, int timeoutMs = 45000)
        {
            var clock = Stopwatch.StartNew();
            byte[] header = ReadExactly(stream, 4, clock, timeoutMs);
            uint length = ((uint)header[0] << 24) | ((uint)header[1] << 16) | ((uint)header[2] << 8) | header[3];
            if (length < 1 || length > MaxFrame) throw new InvalidDataException("Frame length rejected");
            var value = Serializer().DeserializeObject(Utf8.GetString(ReadExactly(stream, (int)length, clock, timeoutMs))) as Dictionary<string, object>;
            if (value == null) throw new InvalidDataException("Expected JSON object");
            return value;
        }
        private static byte[] ReadExactly(Stream stream, int count, Stopwatch clock, int timeoutMs)
        {
            var data = new byte[count];
            for (int offset = 0; offset < count;) {
                int remaining = timeoutMs - (int)Math.Min(int.MaxValue, clock.ElapsedMilliseconds);
                if (remaining <= 0) throw new TimeoutException("Frame deadline exceeded");
                if (stream.CanTimeout) stream.ReadTimeout = remaining;
                int n = stream.Read(data, offset, count - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
            return data;
        }
        internal static void Write(Stream stream, IDictionary<string, object> value)
        {
            var data = Utf8.GetBytes(Serializer().Serialize(value));
            if (data.Length < 1 || data.Length > MaxFrame) throw new InvalidDataException("Frame too large");
            var header = new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length };
            stream.Write(header, 0, 4); stream.Write(data, 0, data.Length); stream.Flush();
        }
        internal static string RandomHex()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Hex(bytes);
        }
        internal static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
        internal static byte[] Token(string hex)
        {
            if (hex == null || hex.Length != 64) throw new InvalidDataException("Invalid key length");
            var data = new byte[32];
            for (int i = 0; i < data.Length; i++) {
                int a = Digit(hex[i * 2]), b = Digit(hex[i * 2 + 1]);
                if (a < 0 || b < 0) throw new InvalidDataException("Invalid key encoding");
                data[i] = (byte)(a * 16 + b);
            }
            return data;
        }
        private static int Digit(char c) { return c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : -1; }
        internal static string Proof(string token, string role, string server, string client)
        {
            Token(server); Token(client);
            using (var hmac = new HMACSHA256(Token(token))) return Hex(hmac.ComputeHash(Utf8.GetBytes(role + ":" + server + ":" + client)));
        }
        internal static bool Equal(string a, string b)
        {
            if (a == null || b == null || a.Length != 64 || b.Length != 64) return false;
            int difference = 0;
            for (int i = 0; i < 64; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }
    }
}
