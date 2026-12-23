using System;
using System.IO;

namespace KeyFlow.Tests
{
    static class Program
    {
        static int Main()
        {
            string temp = Path.Combine(Path.GetTempPath(), "keyflow-native-test-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("KEYFLOW_DATA_DIR", temp);
            try
            {
                // Simulate the poisoned state produced by the old build: the legacy flag is
                // already latched true, while another Edge page currently owns the single
                // MSEdge SMTC session.  A unique fake title must never match it.
                AppCore.Config = new AppConfig();
                AppCore.Config.Enabled = true;
                AppCore.Config.TargetKind = "web";
                AppCore.Config.TargetProvider = "MSEdge|msedge";
                AppCore.Config.TargetPageTitle = "KEYFLOW_GUARD_SENTINEL_9E7D2C1A";
                AppCore.Config.TargetNativeCapable = true;

                string detail;
                bool next = MediaBridge.SendAction(true, AppCore.Config.TargetProvider, out detail);
                Console.WriteLine("mismatch_next=" + next + " detail=" + detail);
                if (next) return 1;
                if (detail.IndexOf("browser-bridge-not-installed", StringComparison.Ordinal) < 0) return 2;

                bool toggle = MediaBridge.SendToggle(AppCore.Config.TargetProvider, out detail);
                Console.WriteLine("mismatch_toggle=" + toggle + " detail=" + detail);
                if (toggle) return 3;

                if (!MediaBridge.TitlesLikelySame("佩佩ep |《Mystic Light Quest》司凤版_哔哩哔哩_bilibili - 用户配置 1", "佩佩ep |《Mystic Light Quest》司凤版"))
                    return 4;
                if (MediaBridge.TitlesLikelySame("佩佩ep |《Mystic Light Quest》司凤版_哔哩哔哩_bilibili - 用户配置 1", "《Little Wish》 | 司凤版"))
                    return 5;
                Console.WriteLine("title_match_positive=true title_match_wrong=false");
                Console.WriteLine("RESULT=PASS");
                return 0;
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }
    }
}
