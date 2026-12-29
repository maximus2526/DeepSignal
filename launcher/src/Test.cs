#if TEST
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeepSignalLauncher
{
    /// <summary>
    /// Only in the test build (build.ps1 -Test). The environment variable DEEPSIGNAL_LAUNCHER_HOME replaces the folder of the settings.
    ///   --list                                     prints what the server offers
    ///   --install 1.5.0 FOLDER [--pause-at BYTES] [--cancel-at BYTES] [--free BYTES] [--write-limit BYTES]
    ///   --unpack ARCHIVE.7z FOLDER
    ///   --delete 1.5.0 FOLDER
    ///   --shots FOLDER RELEASES.json               draws the window in every state
    /// </summary>
    internal static class Test
    {
        public static int Run(string[] a)
        {
            try
            {
                if (a[0] == "--list") return List();
                if (a[0] == "--install") return Install(a);
                if (a[0] == "--unpack") return Unpack(a[1], a[2]);
                if (a[0] == "--delete") { Versions.Delete(a[2], a[1]); Console.WriteLine("deleted"); return 0; }
                if (a[0] == "--shots") return Shots(a[1], File.ReadAllText(a[2]));
            }
            catch (Exception e)
            {
                var known = LauncherException.From(e);
                Console.WriteLine("ERROR " + known.Kind + " | " + known.Message + (known.Kind == Failure.Other ? "\n" + e.StackTrace : ""));
                return 1;
            }
            return 2;
        }

        static int List()
        {
            var l = ReleaseList.Fetch();
            foreach (var r in l.Games) Console.WriteLine(r.Label + " " + r.FileName + " " + r.Size + " " + r.Digest + (r.IsTest ? " test" : ""));
            Console.WriteLine("launcher " + (l.Launcher == null ? "-" : l.Launcher.Label + " newer=" + SelfUpdate.IsNewer(l.Launcher)));
            return 0;
        }

        static long Option(string[] a, string name) { int i = Array.IndexOf(a, name); return i < 0 ? -1 : long.Parse(a[i + 1]); }

        static int Install(string[] a)
        {
            var release = ReleaseList.Fetch().Games.Find(delegate(Release r) { return r.Label == a[1]; });
            if (Option(a, "--free") >= 0) TestHooks.FreeSpace = Option(a, "--free");
            if (Option(a, "--write-limit") >= 0) TestHooks.WriteLimit = Option(a, "--write-limit");
            long pause = Option(a, "--pause-at"), cancel = Option(a, "--cancel-at");
            var job = new InstallJob(release, a[2]); var clock = Stopwatch.StartNew(); var last = (Phase)(-1); int second = -1; long max = 0;
            Console.WriteLine("starts at " + job.Done);
            job.Start();
            while (!job.Wait(50))
            {
                var phase = job.Phase; long done = Interlocked.Read(ref job.Done);
                if (phase != last || (int)clock.Elapsed.TotalSeconds / 5 != second)
                {
                    Console.WriteLine(clock.Elapsed.TotalSeconds.ToString("0.0") + " s " + phase + " " + done + "/" + job.Total + (phase == Phase.Wait ? " wait " + job.WaitSeconds : " " + (job.Speed / 1e6).ToString("0.0") + " MB/s"));
                    last = phase; second = (int)clock.Elapsed.TotalSeconds / 5;
                }
                if (phase == Phase.Download && pause >= 0 && done >= pause) { job.Stop(false); pause = -1; }
                if (cancel >= 0 && done >= cancel) { job.Stop(true); cancel = -1; }
                max = Math.Max(max, Process.GetCurrentProcess().PrivateMemorySize64);
            }
            Console.WriteLine(job.Error != null ? "ERROR " + job.Error.Kind + " | " + job.Error.Message + " | " + T.Error(job.Error) : job.Stopped ? "STOPPED, kept " + InstallJob.PartialSize(a[2], release) : "INSTALLED in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s");
            Console.WriteLine("installed: " + string.Join(", ", Versions.Installed(a[2])) + "; memory " + (max >> 20) + " MB");
            return job.Error != null ? 1 : 0;
        }

        static int Unpack(string archive, string folder)
        {
            var clock = Stopwatch.StartNew(); long done = 0;
            using (var z = new SevenZipArchive(archive)) z.Extract(SafePath.Long(folder), CancellationToken.None, delegate(long n) { done += n; });
            Console.WriteLine("ok " + done + " bytes in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s, memory " + (Process.GetCurrentProcess().PeakWorkingSet64 >> 20) + " MB");
            return 0;
        }

        // ---------------------------------------------------------------- pictures

        static string folder; static MainWindow window;

        static void Shot(string name)
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle);
            var picture = new RenderTargetBitmap(1680, 1050, 144, 144, PixelFormats.Pbgra32); picture.Render(window.Root);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(picture));
            using (var f = File.Create(Path.Combine(folder, name + ".png"))) png.Save(f);
        }

        static void Have(string root, params string[] versions)
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
            foreach (string v in versions) { Directory.CreateDirectory(Versions.FolderOf(root, v)); File.WriteAllBytes(Versions.ExeOf(root, v), new byte[1000000]); }
        }

        static int Shots(string to, string json)
        {
            folder = to; Directory.CreateDirectory(to);
            string games = Path.Combine(Path.GetTempPath(), "ds-launcher-shots"); Settings.Folder = games; TestHooks.ShownFolder = @"D:\Games\DeepSignal";
            var all = ReleaseList.Parse(json); var none = new ReleaseList(); var newest = all.Games[0]; string v = newest.Label;
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            foreach (bool uk in new[] { true, false })
            {
                T.Ukrainian = uk; string p = uk ? "uk_" : "en_"; Func<Failure, long, LauncherException> fail = delegate(Failure k, long n) { return new LauncherException(k, "", n); };
                Have(games);
                window.Pretend(none, true, false, null, null, null, null); Shot(p + "01_loading");
                window.Pretend(none, false, false, fail(Failure.NoInternet, 0), null, null, null); Shot(p + "02_no_internet");
                window.Pretend(none, false, false, null, null, null, null); Shot(p + "02_no_versions");
                window.Pretend(all, false, false, null, null, null, null); Shot(p + "03_download");
                var job = new InstallJob(newest, games); job.Done = newest.Size / 100 * 42; job.TestSpeed(24600000);
                window.Pretend(all, false, false, null, job, v, null); Shot(p + "04_downloading");
                window.PretendQuestion(false); Shot(p + "05_ask_cancel");
                job.Phase = Phase.Wait; job.WaitSeconds = 8; window.Pretend(all, false, false, null, job, v, null); Shot(p + "06_connection_broke");
                job.Phase = Phase.Check; job.Done = job.Total / 3; window.Pretend(all, false, false, null, job, v, null); Shot(p + "07_checking");
                job.Phase = Phase.Unpack; job.Total = 1719273630; job.Done = 1203000000; window.Pretend(all, false, false, null, job, v, null); Shot(p + "08_unpacking");
                window.Pretend(all, false, false, fail(Failure.Space, 2140000000), null, null, null); Shot(p + "09_no_space");
                window.Pretend(all, false, false, fail(Failure.Damaged, 0), null, null, null); Shot(p + "10_damaged");
                Have(games, "1.4.0");
                window.Pretend(all, false, false, null, null, null, null); Shot(p + "11_update");
                job.Phase = Phase.Download; job.Total = newest.Size; job.Done = newest.Size / 7; window.Pretend(all, false, false, null, job, "1.4.0", null); Shot(p + "12_play_while_downloading");
                Directory.CreateDirectory(Path.Combine(games, ".download"));
                using (var f = File.Create(InstallJob.TestPart(games, newest))) f.SetLength(612000000);
                window.Pretend(all, false, false, null, null, null, null); Shot(p + "13_continue");
                Have(games, "1.4.0", v);
                window.Pretend(all, false, false, null, null, null, null); Shot(p + "14_play");
                window.PretendQuestion(true); Shot(p + "15_ask_delete");
                window.Pretend(all, false, false, null, null, v, Process.GetCurrentProcess()); Shot(p + "16_running");
                window.Pretend(all, false, true, null, null, null, null); Shot(p + "17_offline");
                window.Pretend(all, false, false, fail(Failure.Server, 0), null, "1.2.1", null); Shot(p + "18_server_silent");
                all.Launcher = new Release { Label = "9.0.0", Number = new Version(9, 0), Digest = "x" };
                window.Pretend(all, false, false, null, null, null, null); Shot(p + "19_new_launcher"); all.Launcher = null;
            }
            Directory.Delete(games, true);
            return 0;
        }
    }
}
#endif
