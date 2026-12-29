using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace DeepSignalLauncher
{
    /// <summary>One line of the list. Public, because WPF reads the properties.</summary>
    public sealed class VersionRow
    {
        public string Label { get; set; }
        public string Date { get; set; }
        public string Size { get; set; }
        public string State { get; set; }
        public string Badge { get; set; }
        public Visibility StateVisibility { get { return string.IsNullOrEmpty(State) ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility BadgeVisibility { get { return string.IsNullOrEmpty(Badge) ? Visibility.Collapsed : Visibility.Visible; } }
        public string Spoken { get { return string.Join(", ", new[] { Label, Badge, Date, Size, State }); } }
        internal Release Release;                       // null: only on the disk
        internal Version Number;
        internal bool Installed;
        internal long Partial;
    }

    internal sealed class MainWindow : Window
    {
        readonly FrameworkElement root;
        readonly Image background, logo;
        readonly TextBlock tagline, mainText, mainSub, workTitle, workPercent, workDetail, troubleText, offlineText, listTitle, notesTitle, notesDate, folderTitle, folderText, versionText, askTitle, askText;
        readonly Button mainButton, pauseButton, cancelButton, oldButton, folderButton, deleteButton, changeButton, launcherButton, languageButton, minimizeButton, closeButton, askNo, askYes, retryButton;
        readonly Border work, workBar, trouble, notes, notesFoot;
        readonly StackPanel workButtons, notesBody; readonly ScrollViewer notesScroll;
        readonly ListBox list; readonly Grid ask;
        readonly DispatcherTimer timer;

        ReleaseList releases = new ReleaseList();
        List<VersionRow> rows = new List<VersionRow>();
        InstallJob job; LauncherException error; Process game; string gameVersion;
        bool loading = true, offline, deleting, updatingLauncher, filling, chosen;
        CancellationTokenSource launcherStop;
        Action mainAction, askAction;

        public MainWindow()
        {
            using (var s = App.Resource("Window.xaml")) root = (FrameworkElement)XamlReader.Load(s);
            background = Find<Image>("Background"); logo = Find<Image>("Logo");
            tagline = Find<TextBlock>("Tagline"); mainText = Find<TextBlock>("MainText"); mainSub = Find<TextBlock>("MainSub");
            workTitle = Find<TextBlock>("WorkTitle"); workPercent = Find<TextBlock>("WorkPercent"); workDetail = Find<TextBlock>("WorkDetail");
            troubleText = Find<TextBlock>("TroubleText"); offlineText = Find<TextBlock>("OfflineText"); listTitle = Find<TextBlock>("ListTitle");
            notesTitle = Find<TextBlock>("NotesTitle"); notesDate = Find<TextBlock>("NotesDate"); folderTitle = Find<TextBlock>("FolderTitle"); folderText = Find<TextBlock>("FolderText");
            versionText = Find<TextBlock>("VersionText"); askTitle = Find<TextBlock>("AskTitle"); askText = Find<TextBlock>("AskText");
            mainButton = Find<Button>("MainButton"); pauseButton = Find<Button>("PauseButton"); cancelButton = Find<Button>("CancelButton"); oldButton = Find<Button>("OldButton");
            folderButton = Find<Button>("FolderButton"); deleteButton = Find<Button>("DeleteButton"); changeButton = Find<Button>("ChangeButton"); launcherButton = Find<Button>("LauncherButton");
            languageButton = Find<Button>("LanguageButton"); minimizeButton = Find<Button>("MinimizeButton"); closeButton = Find<Button>("CloseButton"); askNo = Find<Button>("AskNo"); askYes = Find<Button>("AskYes"); retryButton = Find<Button>("RetryButton");
            work = Find<Border>("Work"); workBar = Find<Border>("WorkBar"); trouble = Find<Border>("Trouble"); notes = Find<Border>("Notes"); notesFoot = Find<Border>("NotesFoot");
            workButtons = Find<StackPanel>("WorkButtons"); notesBody = Find<StackPanel>("NotesBody"); notesScroll = Find<ScrollViewer>("NotesScroll");
            list = Find<ListBox>("List"); ask = Find<Grid>("Ask");

            background.Source = Picture("background.jpg");
            Icon = Picture("icon.ico");
            BuildWindow();

            mainButton.Click += delegate { if (mainAction != null) mainAction(); };
            pauseButton.Click += delegate { if (job != null) job.Stop(false); };
            cancelButton.Click += delegate { AskCancelJob(); };
            oldButton.Click += delegate { var old = NewestInstalled(); if (old != null) Play(old); };
            folderButton.Click += delegate { var r = Selected; if (r != null) Shell.Open(Versions.FolderOf(Settings.Folder, r.Label)); };
            deleteButton.Click += delegate { AskDelete(); };
            changeButton.Click += delegate { ChangeFolder(); };
            retryButton.Click += delegate { if (!loading) Reload(); };
            launcherButton.Click += delegate { UpdateLauncher(); };
            languageButton.Click += delegate { T.Ukrainian = !T.Ukrainian; Settings.Save(); FillRows(); };
            minimizeButton.Click += delegate { WindowState = WindowState.Minimized; };
            closeButton.Click += delegate { Close(); };
            askNo.Click += delegate { CloseQuestion(); };
            askYes.Click += delegate { var a = askAction; CloseQuestion(); if (a != null) a(); };
            list.SelectionChanged += delegate { if (!filling) { chosen = true; error = null; ShowNotes(); Refresh(); } };
            PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape && ask.Visibility == Visibility.Visible) { CloseQuestion(); e.Handled = true; } };

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += delegate { ShowProgress(); };
        }

        E Find<E>(string name) where E : class { return (E)root.FindName(name); }

        static ImageSource Picture(string name)
        {
            using (var s = App.Resource(name))
            {
                var p = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); p.Freeze(); return p;
            }
        }

        void BuildWindow()
        {
            // On a small or strongly magnified screen the whole window becomes smaller.
            double scale = Math.Min(1, Math.Min((SystemParameters.WorkArea.Height - 16) / root.Height, (SystemParameters.WorkArea.Width - 16) / root.Width));
            if (scale < 1) root.LayoutTransform = new ScaleTransform(scale, scale);
            Content = root; Width = root.Width * scale; Height = root.Height * scale;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.CanMinimize;
            Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x10));
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 38 * scale, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            TaskbarItemInfo = new TaskbarItemInfo();
        }

        // ---------------------------------------------------------------- life

        public void Begin()
        {
            releases = ReleaseList.FromCache();
            FillRows();
            string folder = Settings.Folder;
            Task.Factory.StartNew(delegate { SelfUpdate.RemoveOld(); Versions.CleanUp(folder); });
            Reload();
        }

        void Reload()
        {
            loading = true; error = null; Refresh();
            Task.Factory.StartNew<object>(delegate { try { return ReleaseList.Fetch(); } catch (Exception e) { return LauncherException.From(e); } })
                .ContinueWith(delegate(Task<object> t)
                {
                    loading = false;
                    var fresh = t.Result as ReleaseList;
                    if (fresh != null)
                    {
                        releases = fresh; offline = false;
                        if (job == null) InstallJob.Sweep(Settings.Folder, releases.Games);
                    }
                    else { offline = true; if (error == null && rows.Count == 0) error = (LauncherException)t.Result; }
                    FillRows();
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (launcherStop != null) launcherStop.Cancel();
            if (job == null) return;
            Hide(); job.Stop(false); job.Wait(5000);                    // the downloaded part stays, next time it goes on
        }

        public void ComeForward()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Show(); Activate(); Topmost = true; Topmost = false;
        }

        // ---------------------------------------------------------------- list

        VersionRow Selected { get { return list.SelectedItem as VersionRow; } }
        VersionRow NewestInstalled() { return rows.Find(delegate(VersionRow r) { return r.Installed; }); }

        void FillRows()
        {
            var before = Selected; string keep = before != null && chosen ? before.Label : null;     // without a choice of the person the newest one is shown
            var installed = Versions.Installed(Settings.Folder);
            rows = new List<VersionRow>();
            bool newest = true;
            foreach (var r in releases.Games)
            {
                if (rows.Exists(delegate(VersionRow x) { return x.Label == r.Label; })) continue;
                var row = new VersionRow { Release = r, Label = r.Label, Number = r.Number, Date = T.Date(r.Published), Size = T.Size(r.Size), Installed = installed.Contains(r.Label), Partial = InstallJob.PartialSize(Settings.Folder, r) };
                if (r.IsTest) row.Badge = T.Test; else if (newest) { row.Badge = T.Newest; newest = false; }
                rows.Add(row);
            }
            foreach (string label in installed)
            {
                if (rows.Exists(delegate(VersionRow x) { return x.Label == label; })) continue;
                Version number; string same; ReleaseList.ParseVersion(label, out number, out same);
                rows.Add(new VersionRow { Label = label, Number = number, Date = "", Size = "", Installed = true });
            }
            rows.Sort(delegate(VersionRow a, VersionRow b) { int c = b.Number.CompareTo(a.Number); return c != 0 ? c : string.CompareOrdinal(b.Label, a.Label); });
            foreach (var row in rows) row.State = row.Installed ? T.Installed : row.Partial > 0 ? T.Partly : null;

            filling = true;
            list.ItemsSource = rows;
            list.SelectedItem = rows.Find(delegate(VersionRow r) { return r.Label == keep; }) ?? Newest() ?? (rows.Count > 0 ? rows[0] : null);
            filling = false;
            ShowNotes(); Refresh();
        }

        VersionRow Newest() { return rows.Find(delegate(VersionRow r) { return r.Release != null && !r.Release.IsTest; }); }

        void ShowNotes()
        {
            var r = Selected;
            notes.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible;
            if (r == null) return;
            notesTitle.Text = "Deep Signal " + r.Label;
            notesDate.Text = r.Release == null ? T.Installed : r.Date + " · " + r.Size;
            Markdown.Show(notesBody, r.Release == null ? T.OnlyHere : r.Release.Notes);
            notesScroll.ScrollToTop();
        }

        // ---------------------------------------------------------------- what is shown

        void Refresh()
        {
            Title = T.WindowTitle;
            logo.Source = Picture(T.Ukrainian ? "logo_uk.png" : "logo_en.png");
            tagline.Text = T.Tagline; listTitle.Text = T.VersionsTitle; languageButton.Content = T.OtherLanguage;
            AutomationProperties.SetName(minimizeButton, T.Minimize); AutomationProperties.SetName(closeButton, T.Close);
            folderTitle.Text = T.GamesFolder; folderText.Text = Settings.Folder; folderText.ToolTip = Settings.Folder; changeButton.Content = T.Change; changeButton.IsEnabled = job == null && !deleting;
#if TEST
            if (TestHooks.ShownFolder != null) folderText.Text = TestHooks.ShownFolder;
#endif
            versionText.Text = "DEEP SIGNAL LAUNCHER  v" + App.Version;
            folderButton.Content = T.OpenFolder; deleteButton.Content = deleting ? T.Deleting : T.DeleteVersion;
            pauseButton.Content = T.Pause; cancelButton.Content = T.Cancel;

            var r = Selected; var old = NewestInstalled(); bool running = game != null;
            listTitle.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            notesFoot.Visibility = r != null && r.Installed ? Visibility.Visible : Visibility.Collapsed;
            deleteButton.IsEnabled = !deleting && !(running && r != null && gameVersion == r.Label);

            bool here = job != null && r != null && job.Release.Label == r.Label;
            work.Visibility = job != null ? Visibility.Visible : Visibility.Collapsed;
            mainButton.Visibility = here ? Visibility.Collapsed : Visibility.Visible;
            work.Margin = new Thickness(0, here ? 0 : 10, 0, 0);
            oldButton.Visibility = Visibility.Collapsed;

            if (r == null)
            {
                if (loading) Main(T.Loading, null, null); else Main(T.Again, error == null ? T.NoVersions : null, Reload);
            }
            else if (r.Installed)
            {
                if (running) Main(T.Running, T.Version(gameVersion), null);
                else Main(T.Play, T.Version(r.Label), deleting ? (Action)null : delegate { Play(Selected); });
            }
            else if (job != null) Main(T.Download, T.WaitForOther(job.Release.Label), null);
            else if (r.Partial > 0) Main(T.Resume, T.PartOf(r.Partial, r.Release.Size), Install);
            else if (old != null && r.Number > old.Number) Main(T.Update, old.Label + " → " + r.Label + " · " + r.Size, Install);
            else Main(T.Download, T.Version(r.Label) + " · " + r.Size, Install);

            if (r != null && !r.Installed && old != null && !running && !deleting && r.Number > old.Number) { oldButton.Content = T.PlayOld(old.Label); oldButton.Visibility = Visibility.Visible; }

            trouble.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
            if (error != null) troubleText.Text = T.Error(error);
            offlineText.Visibility = offline && error == null && rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed; offlineText.Text = T.Offline;
            retryButton.Visibility = offlineText.Visibility; retryButton.Content = loading ? T.Loading : T.Again;

            launcherButton.Visibility = SelfUpdate.IsNewer(releases.Launcher) ? Visibility.Visible : Visibility.Collapsed;
            if (releases.Launcher != null) { launcherButton.Content = updatingLauncher ? T.UpdatingLauncher : T.UpdateLauncher; launcherButton.ToolTip = T.NewLauncher(releases.Launcher.Label); }
            launcherButton.IsEnabled = !updatingLauncher && job == null;
            ShowProgress();
        }

        void Main(string text, string sub, Action action)
        {
            mainText.Text = text; mainText.FontSize = text.Length > 18 ? 21 : 25; mainSub.Text = sub; mainSub.Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible;
            mainAction = action; mainButton.IsEnabled = action != null;
            AutomationProperties.SetName(mainButton, text + " " + sub);
        }

        void ShowProgress()
        {
            var info = TaskbarItemInfo;
            if (job == null) { timer.Stop(); info.ProgressState = error != null ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None; if (error != null) info.ProgressValue = 1; return; }
            var phase = job.Phase; long done = Interlocked.Read(ref job.Done), total = Math.Max(1, Interlocked.Read(ref job.Total));
            double part = Math.Max(0, Math.Min(1, (double)done / total)), speed = job.Speed; string v = job.Release.Label;
            workTitle.Text = phase == Phase.Check ? T.Checking(v) : phase == Phase.Unpack ? T.Unpacking(v) : phase == Phase.Finish ? T.Finishing : T.Downloading(v);
            workPercent.Text = phase == Phase.Finish ? "" : (int)(part * 100) + " %";
            workBar.Width = part * 314;
            workDetail.Text = phase == Phase.Wait ? T.Reconnect(job.WaitSeconds)
                : phase == Phase.Download ? T.Amount(done, total) + (speed > 0 ? " · " + T.PerSecond(speed) + " · " + T.Left((total - done) / speed) : "")
                : phase == Phase.Unpack ? T.Amount(done, total) : "";
            pauseButton.Visibility = job.CanPause ? Visibility.Visible : Visibility.Collapsed;
            cancelButton.Visibility = phase == Phase.Finish ? Visibility.Collapsed : Visibility.Visible;
            info.ProgressState = phase == Phase.Wait ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal; info.ProgressValue = part;
        }

        void Question(string title, string text, string yes, Action action)
        {
            askTitle.Text = title; askText.Text = text; askYes.Content = yes; askNo.Content = T.Keep; askAction = action;
            mainButton.IsDefault = false; ask.Visibility = Visibility.Visible; askNo.Focus();
        }

        void CloseQuestion() { ask.Visibility = Visibility.Collapsed; askAction = null; mainButton.IsDefault = true; }

        // ---------------------------------------------------------------- actions

        void Install()
        {
            var r = Selected; if (r == null || r.Release == null || job != null) return;
            error = null;
            job = new InstallJob(r.Release, Settings.Folder);
            job.Finished += delegate { Dispatcher.BeginInvoke(new Action(JobFinished)); };
            job.Start(); timer.Start(); Refresh();
        }

        void JobFinished()
        {
            var done = job; job = null; error = done.Error;
            if (askAction != null) CloseQuestion();
            FillRows();
            if (error != null && (error.Kind == Failure.Gone || error.Kind == Failure.Damaged)) { var e = error; Reload(); error = e; Refresh(); }     // perhaps the release was replaced: look at the list again
        }

        void AskCancelJob()
        {
            var j = job; if (j == null) return;
            Question(T.AskCancel, j.CanPause ? T.AskCancelText(T.Size(Interlocked.Read(ref j.Done))) : T.AskCancelUnpack, T.YesCancel, delegate { if (job == j) j.Stop(true); });
        }

        void AskDelete()
        {
            var r = Selected; if (r == null || !r.Installed) return;
            string folder = Settings.Folder; long size = 0;
            try { foreach (var f in new DirectoryInfo(Versions.FolderOf(folder, r.Label)).EnumerateFiles("*", SearchOption.AllDirectories)) size += f.Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Question(T.AskDelete(r.Label), T.AskDeleteText(T.Size(size)), T.YesDelete, delegate
            {
                deleting = true; error = null; Refresh();
                Task.Factory.StartNew<LauncherException>(delegate { try { Versions.Delete(folder, r.Label); return null; } catch (Exception e) { return LauncherException.From(e); } })
                    .ContinueWith(delegate(Task<LauncherException> t) { deleting = false; error = t.Result; FillRows(); }, TaskScheduler.FromCurrentSynchronizationContext());
            });
        }

        void ChangeFolder()
        {
            string path = Shell.PickFolder(new WindowInteropHelper(this).Handle, T.PickFolder, Settings.Folder);
            if (path == null || job != null) return;
            // A folder with other things in it gets a folder of its own for the game; one that already holds versions is taken as it is.
            try
            {
                bool other = Directory.GetFileSystemEntries(path).Length > 0 && !Versions.Contains(path) && !string.Equals(Path.GetFileName(path), "DeepSignal", StringComparison.OrdinalIgnoreCase);
                if (other || Path.GetPathRoot(path) == path) path = Path.Combine(path, "DeepSignal");
                Directory.CreateDirectory(path);
                string probe = Path.Combine(path, ".write-test"); File.WriteAllText(probe, ""); File.Delete(probe);
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException)) throw;
                error = new LauncherException(Failure.Folder, e.Message); Refresh(); return;
            }
            error = null; Settings.Folder = path; Settings.Save(); FillRows();
        }

        void Play(VersionRow r)
        {
            if (r == null || !r.Installed || game != null) return;
            error = null;
            try
            {
                string exe = Versions.ExeOf(Settings.Folder, r.Label);
                var p = Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false });
                game = p; gameVersion = r.Label; DateTime started = DateTime.UtcNow;
                p.EnableRaisingEvents = true;
                p.Exited += delegate { Dispatcher.BeginInvoke(new Action(delegate { GameEnded(p, DateTime.UtcNow - started); })); };
                WindowState = WindowState.Minimized;
            }
            catch (Win32Exception e) { error = new LauncherException(Failure.Start, e.Message); }
            Refresh();
        }

        void GameEnded(Process p, TimeSpan after)
        {
            if (game != p) return;
            bool failed = false;
            try { failed = p.ExitCode != 0 && after < TimeSpan.FromSeconds(20); } catch (InvalidOperationException) { }
            game = null; p.Dispose();
            if (failed) { error = new LauncherException(Failure.Start, "exit"); WindowState = WindowState.Normal; }
            Refresh();
        }

        void UpdateLauncher()
        {
            var r = releases.Launcher; if (updatingLauncher || job != null || !SelfUpdate.IsNewer(r)) return;
            updatingLauncher = true; error = null; Refresh();
            launcherStop = new CancellationTokenSource(); var token = launcherStop.Token;
            Task.Factory.StartNew<LauncherException>(delegate { try { SelfUpdate.Run(r, token); return null; } catch (Exception e) { return LauncherException.From(e); } })
                .ContinueWith(delegate(Task<LauncherException> t)
                {
                    updatingLauncher = false; launcherStop = null;
                    if (t.Result == null) { Program.Restart = true; Close(); return; }
                    if (t.Result.Kind == Failure.Folder && r.Page != null && Source.IsSafe(r.Page)) Shell.Open(r.Page);       // the exe lies where it may not be changed: the person loads it by hand
                    else error = t.Result;
                    Refresh();
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

#if TEST
        // ---------------------------------------------------------------- pictures of every state, see Test.cs
        internal FrameworkElement Root { get { return root; } }
        internal void Pretend(ReleaseList l, bool isLoading, bool isOffline, LauncherException e, InstallJob j, string select, Process running)
        {
            CloseQuestion(); releases = l; loading = isLoading; offline = isOffline; error = e; job = j; game = running; gameVersion = select;
            filling = true; list.SelectedItem = null; FillRows();
            if (select != null) { filling = true; list.SelectedItem = rows.Find(delegate(VersionRow r) { return r.Label == select; }); filling = false; }
            ShowNotes(); Refresh();
        }
        internal void PretendQuestion(bool delete) { if (delete) AskDelete(); else AskCancelJob(); }
        internal void PressMain() { mainAction(); }
#endif
    }
}
