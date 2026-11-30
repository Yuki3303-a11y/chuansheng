// Shortcut.cs — 建带 AppUserModelID 的开始菜单快捷方式（Windows 通知的前置条件）
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PhoneAudioTray
{
    internal static class Shortcut
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupName = "PhoneAudioTray";
        private const string ExplorerVerb = @"Software\Classes\*\shell\PhoneAudioTray.SendToPhone";
        private const string ExplorerSendChild = @"ExtendedSubCommandsKey\shell\Send";
        private const string ExplorerOwner = "PhoneAudioTrayOwned";
        private const string ExplorerArguments = " " + Cli.ExplorerSendOption + " \"%1\"";

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private static string ExplorerCommand(string executable)
        {
            return Transfer.Arg(executable) + ExplorerArguments;
        }

        internal static void SetExplorerSend(bool enabled)
        {
            if (SetExplorerSend(Registry.CurrentUser, System.Windows.Forms.Application.ExecutablePath, enabled))
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
        }

        internal static bool SetExplorerSend(RegistryKey root, string executable, bool enabled)
        {
            string currentCommand = null;
            using (var existing = root.OpenSubKey(ExplorerVerb))
            {
                if (existing != null)
                {
                    using (var command = existing.OpenSubKey(ExplorerSendChild + @"\command"))
                        currentCommand = command == null ? null : command.GetValue(null) as string;
                    if (!Equals(existing.GetValue(ExplorerOwner), 1) ||
                        (currentCommand != null && !currentCommand.EndsWith(ExplorerArguments, StringComparison.Ordinal)))
                    {
                        if (!enabled) return false;
                        throw new InvalidOperationException("已存在同名的资源管理器菜单。");
                    }
                }
            }

            var desiredCommand = ExplorerCommand(executable);
            if (!enabled)
            {
                // The command itself identifies the current executable, including after a newer copy starts.
                if (!string.Equals(currentCommand, desiredCommand, StringComparison.OrdinalIgnoreCase)) return false;
                root.DeleteSubKeyTree(ExplorerVerb, false);
                return true;
            }

            using (var menu = root.CreateSubKey(ExplorerVerb))
            {
                menu.SetValue(ExplorerOwner, 1);
                menu.SetValue("MUIVerb", "传声");
                menu.SetValue("MultiSelectModel", "Single");
                using (var send = menu.CreateSubKey(ExplorerSendChild))
                {
                    send.SetValue("MUIVerb", "发送到手机");
                    send.SetValue("MultiSelectModel", "Single");
                    using (var command = send.CreateSubKey("command"))
                        command.SetValue("", desiredCommand);
                }
            }
            return true;
        }

        public static bool StartupEnabled
        {
            get
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && !string.IsNullOrEmpty(key.GetValue(StartupName) as string);
            }
        }

        public static void SetStartup(bool enabled)
        {
            // 使用便携版入口路径，而不是释放 ADB/scrcpy 的 BaseDir。
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    key.SetValue(StartupName, "\"" + System.Windows.Forms.Application.ExecutablePath + "\"", Microsoft.Win32.RegistryValueKind.String);
                else
                    key.DeleteValue(StartupName, false);
            }
        }

        // ---- COM 定义 ----
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class CShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY { public Guid fmtid; public int pid; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public short vt;
            [FieldOffset(8)] public IntPtr pointerValue;
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
        private interface IPropertyStore
        {
            void GetCount(out uint cProps);
            void GetAt(uint iProp, out PROPERTYKEY pkey);
            void GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            void SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            void Commit();
        }

        // PKEY_AppUserModel_ID = {9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3}, 5
        private static readonly Guid PKEY_AppUserModel_ID_Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
        private const int PKEY_AppUserModel_ID_Pid = 5;
        private const short VT_LPWSTR = 31;

        /// <summary>开始菜单路径：「开始菜单\程序\传声.lnk」</summary>
        public static string StartMenuLnk
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs), "传声.lnk");
            }
        }

        /// <summary>更新托盘入口及通知点击处理程序，兼容旧版快捷方式。</summary>
        public static bool Ensure(string targetExe, string iconPath, string appId, string description)
        {
            try
            {
                var lnk = StartMenuLnk;
                IShellLinkW link = (IShellLinkW)new CShellLink();
                link.SetPath(targetExe);
                link.SetWorkingDirectory(Path.GetDirectoryName(targetExe));
                if (!string.IsNullOrEmpty(description)) link.SetDescription(description);
                if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, 0);

                // 关键：给快捷方式打上 AppUserModelID
                var store = (IPropertyStore)link;
                var key = new PROPERTYKEY
                {
                    fmtid = PKEY_AppUserModel_ID_Fmtid,
                    pid = PKEY_AppUserModel_ID_Pid
                };
                var pv = new PROPVARIANT
                {
                    vt = VT_LPWSTR,
                    pointerValue = Marshal.StringToCoTaskMemUni(appId)
                };
                try
                {
                    store.SetValue(ref key, ref pv);

                }
                finally
                {
                    if (pv.pointerValue != IntPtr.Zero) Marshal.FreeCoTaskMem(pv.pointerValue);
                }

                key.pid = 26; // PKEY_AppUserModel_ToastActivatorCLSID
                pv.vt = 72; // VT_CLSID
                pv.pointerValue = Marshal.AllocCoTaskMem(16);
                try {
                    Marshal.StructureToPtr(typeof(PhoneToastCallback).GUID, pv.pointerValue, false);
                    store.SetValue(ref key, ref pv);
                    store.Commit();
                } finally { Marshal.FreeCoTaskMem(pv.pointerValue); }

                var persist = (IPersistFile)link;
                persist.Save(lnk, true);
                Marshal.ReleaseComObject(link);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
