using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace GuardStudy.Desktop
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            if (string.Equals(Path.GetPathRoot(root), @"C:\", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("请将便携目录完整解压到非 C 盘，再启动。", "卫戍补课");
                return 2;
            }
            bool restartTest = args.Contains("--self-test-restart");
            bool frameTest = args.Contains("--self-test-frame");
            bool selfTest = frameTest || restartTest || args.Contains("--self-test");
            string data = Path.Combine(root, selfTest ? "data-test" : "data");
            try
            {
                Directory.CreateDirectory(data);
                PrepareProcessDirectories(data);
                using (var instanceLock = new FileStream(Path.Combine(data, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    if (frameTest)
                    {
                        string log = Path.Combine(data, "result.txt");
                        File.WriteAllText(log, "卫戍补课 实况参考帧验收" + Environment.NewLine);
                        var vocabulary = Core.Vocabulary.Load(Path.Combine(root, "wordlists"));
                        StrongholdAutoChecks.Run(Path.Combine(data, "stronghold-checks"), vocabulary,
                            message => File.AppendAllText(log, "PASS " + message + Environment.NewLine));
                        return 0;
                    }
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    var window = new DeskWindow(root, data);
                    app.MainWindow = window;
                    if (selfTest)
                    {
                        window.Loaded += async (_, __) =>
                        {
                            try
                            {
                                await Task.Yield();
                                if (restartTest) window.RunRestartAcceptance();
                                else await Acceptance.Run(window);
                                app.Shutdown(0);
                            }
                            catch (Exception error)
                            {
                                File.AppendAllText(Path.Combine(data, "result.txt"), "FAIL " + error + Environment.NewLine);
                                app.Shutdown(1);
                            }
                        };
                    }
                    return app.Run(window);
                }
            }
            catch (Exception error)
            {
                if (selfTest)
                {
                    File.AppendAllText(Path.Combine(data, "result.txt"), "FAIL " + error + Environment.NewLine);
                    return 1;
                }
                MessageBox.Show("无法启动，请确认便携目录可写且没有另一个实例。\n" + error.Message, "卫戍补课");
                return 1;
            }
        }

        private static void PrepareProcessDirectories(string data)
        {
            string scratch = Path.Combine(data, "process");
            foreach (var entry in new[] { "TEMP|temp", "TMP|temp", "APPDATA|roaming", "LOCALAPPDATA|local", "USERPROFILE|profile", "XDG_CACHE_HOME|cache" })
            {
                var item = entry.Split('|');
                var directory = Directory.CreateDirectory(Path.Combine(scratch, item[1])).FullName;
                Environment.SetEnvironmentVariable(item[0], directory, EnvironmentVariableTarget.Process);
            }
        }
    }
}
