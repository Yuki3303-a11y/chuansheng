using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace PhoneAudioTray
{
    // Explicit device harness: exercises the production collaboration UI without stopping old audio.
    internal static class CooperationDeviceCheck
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length < 1 || args.Length > 2 || (args.Length == 2 && args[1] != "--notifications")) return 2;
            Program.BaseDir = args[0];
            typeof(Program).GetField("_adb", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, Path.Combine(args[0], "adb.exe"));
            Application.EnableVisualStyles();
            Cooperation.Changed += () => Console.WriteLine(Cooperation.State);
            try {
                Cooperation.Initialize();
                if (Cooperation.Settings.Serial.Length == 0) Cooperation.Pair();
                // Opt-in flag used only after the user has authorized notification access.
                if (args.Length == 2) Cooperation.Permissions(true, false, false, false);
                var poll = new Timer { Interval = 1000 };
                int count = -1;
                poll.Tick += (s,e) => { int next = Cooperation.Notifications.Snapshot().Length; if (next != count) { count = next; Console.WriteLine("Mirrored notification count: " + count); } };
                poll.Start();
                using (var window = new CooperationDialog()) Application.Run(window);
                poll.Dispose();
                return 0;
            } finally { Cooperation.Stop(); PhoneToast.Close(); }
        }
    }
}
