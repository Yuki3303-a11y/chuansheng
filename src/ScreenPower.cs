using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PhoneAudioTray
{
    // Use scrcpy's own controller so its Android cleanup owns display restoration.
    internal static class ScreenPower
    {
        internal static string LaunchArguments(bool video, bool screenOff)
        {
            return video ? " --shortcut-mod=lalt,lsuper --stay-awake" + (screenOff ? " --turn-screen-off" : "") : "";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Mouse { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)]
        private struct InputData { [FieldOffset(0)] public Keyboard Keyboard; [FieldOffset(0)] public Mouse Mouse; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Input { public uint Type; public InputData Data; }
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);

        private static Input Key(ushort key, bool up)
        {
            return new Input { Type = 1, Data = new InputData { Keyboard = new Keyboard { Key = key, Flags = up ? 2u : 0u } } };
        }

        internal static string Request(Session session, bool off)
        {
            if (session == null || session.IsMic || !session.IsVideo || session.Proc == null)
                return "ERR 没有可控制的画面会话";
            try {
                if (session.Proc.HasExited) return "ERR 画面会话已退出";
                // Never release keys physically held by the user, or combine them with our shortcut.
                foreach (var key in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x4F })
                    if ((GetAsyncKeyState(key) & 0x8000) != 0) return "ERR 请松开 Shift/Ctrl/Alt/Win/O 后重试";
                var window = NativeWin.FindWindowByPid(session.Proc.Id);
                if (window == IntPtr.Zero) return "ERR 画面窗口尚未就绪";
                SetForegroundWindow(window);
                uint pid;
                NativeWin.GetWindowThreadProcessId(window, out pid);
                if (NativeWin.GetForegroundWindow() != window || pid != (uint)session.Proc.Id)
                    return "ERR 无法聚焦画面窗口，请先点击画面后重试";
                var keys = new List<Input>();
                keys.Add(Key(0xA4, false)); // lalt is one of scrcpy's stock shortcut modifiers.
                if (!off) keys.Add(Key(0xA0, false));
                keys.Add(Key(0x4F, false)); keys.Add(Key(0x4F, true));
                if (!off) keys.Add(Key(0xA0, true));
                keys.Add(Key(0xA4, true));
                var input = keys.ToArray();
                var sent = SendInput((uint)input.Length, input, Marshal.SizeOf(typeof(Input)));
                if (sent != input.Length) {
                    // Release only keys whose down events were accepted; report uncertainty.
                    var release = new List<Input>();
                    if (sent >= (off ? 2 : 3)) release.Add(Key(0x4F, true));
                    if (!off && sent >= 2) release.Add(Key(0xA0, true));
                    if (sent >= 1) release.Add(Key(0xA4, true));
                    if (release.Count > 0) SendInput((uint)release.Count, release.ToArray(), Marshal.SizeOf(typeof(Input)));
                    return "ERR 快捷键发送不完整，屏幕状态未确认，请检查手机后重试";
                }
                return "OK 已发送" + (off ? "熄屏" : "亮屏") + "请求（实际状态请查看手机）";
            } catch (Exception ex) { return "ERR 屏幕控制失败：" + ex.Message; }
        }
    }
}
