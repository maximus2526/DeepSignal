using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("Deep Signal Launcher")]
[assembly: AssemblyProduct("Deep Signal")]
[assembly: AssemblyVersion(DeepSignalLauncher.App.Version + ".0")]
[assembly: AssemblyFileVersion(DeepSignalLauncher.App.Version + ".0")]
[assembly: AssemblyInformationalVersion(DeepSignalLauncher.App.Version)]
// Windows 10 1809 brings .NET Framework 4.7.2, so nothing newer may be used.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2", FrameworkDisplayName = ".NET Framework 4.7.2")]

namespace DeepSignalLauncher
{
    internal static class Program
    {
        /// <summary>Set after the launcher replaced itself: the new one is started when this one has let go.</summary>
        public static bool Restart;

        [STAThread]
        static int Main(string[] args)
        {
            Source.Load(); Settings.Load();
#if TEST
            if (args.Length > 0 && args[0].StartsWith("--")) return Test.Run(args);
#endif
            bool first;
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeepSignalLauncher.Show", out first))
            {
                if (!first) { show.Set(); return 0; }                   // already open: bring that window to the front
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var window = new MainWindow();
                app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                {
                    e.Handled = true;
                    MessageBox.Show(window, T.Error(LauncherException.From(e.Exception)), T.WindowTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                };
                ThreadPool.RegisterWaitForSingleObject(show, delegate { window.Dispatcher.BeginInvoke(new Action(window.ComeForward)); }, null, -1, false);
                window.Loaded += delegate { window.Begin(); };
                app.Run(window);
            }
            if (Restart) using (Process.Start(new ProcessStartInfo(App.ExePath) { UseShellExecute = false })) { }
            return 0;
        }
    }
}
