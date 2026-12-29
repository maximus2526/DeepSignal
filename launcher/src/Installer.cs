using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeepSignalLauncher
{
    internal static class Disk
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetDiskFreeSpaceEx(string folder, out ulong available, out ulong total, out ulong free);

        public static bool IsFull(Exception e) { return e is IOException && ((e.HResult & 0xFFFF) == 112 || (e.HResult & 0xFFFF) == 39); }

        /// <summary>Throws when the folder's disk has less than this many bytes left.</summary>
        public static void Need(string folder, long bytes)
        {
            ulong free, a, b;
            if (!GetDiskFreeSpaceEx(folder.TrimEnd('\\') + "\\", out free, out a, out b)) return;    // unknown: a full disk will still be noticed while writing
            long have = (long)Math.Min(free, long.MaxValue);
#if TEST
            if (TestHooks.FreeSpace.HasValue) have = TestHooks.FreeSpace.Value;
#endif
            if (have < bytes) throw new LauncherException(Failure.Space, "too little space", bytes - have);
        }
    }

    /// <summary>The versions on the disk: folders "DeepSignal 1.5.0" with DeepSignal.exe inside.</summary>
    internal static class Versions
    {
        const string Prefix = "DeepSignal ", Exe = "DeepSignal.exe";

        public static string FolderOf(string root, string label) { return Path.Combine(root, Prefix + label); }
        public static string ExeOf(string root, string label) { return Path.Combine(FolderOf(root, label), Exe); }
        public static bool IsInstalled(string root, string label) { return File.Exists(ExeOf(root, label)); }
        public static bool Contains(string root) { return Installed(root).Count > 0; }

        public static List<string> Installed(string root)
        {
            var result = new List<string>();
            try
            {
                foreach (string dir in Directory.GetDirectories(root, Prefix + "*"))
                {
                    Version number; string label, name = Path.GetFileName(dir).Substring(Prefix.Length);
                    if (ReleaseList.ParseVersion(name, out number, out label) && label == name && IsInstalled(root, name)) result.Add(name);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }

        // The folder is renamed first and emptied afterwards: a half deleted version is never offered,
        // and when the game is running, the rename fails and nothing is lost.
        public static void Delete(string root, string label)
        {
            string folder = FolderOf(root, label), away = Path.Combine(root, ".delete-" + label);
            if (IsRunning(root, label)) throw new LauncherException(Failure.InUse, "the game is running");
            RemoveFolder(away);
            try { Directory.Move(SafePath.Long(folder), SafePath.Long(away)); }
            catch (IOException e) { throw new LauncherException(Failure.InUse, e.Message); }
            catch (UnauthorizedAccessException e) { throw new LauncherException(Failure.InUse, e.Message); }
            RemoveFolder(away);
        }

        public static bool IsRunning(string root, string label)
        {
            string exe = Path.GetFullPath(ExeOf(root, label)); bool found = false;
            foreach (var p in Process.GetProcessesByName("DeepSignal"))
                using (p)
                {
                    try { found |= string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            return found;
        }

        public static void RemoveFolder(string path)
        {
            path = SafePath.Long(path);
            for (int attempt = 0; Directory.Exists(path); attempt++)
            {
                try
                {
                    foreach (string f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                        if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
                    Directory.Delete(path, true);
                }
                catch (IOException) { if (attempt > 8) throw; }
                catch (UnauthorizedAccessException) { if (attempt > 8) throw; }
                if (Directory.Exists(path)) Thread.Sleep(250);          // a virus scanner may still hold a file
            }
        }

        /// <summary>Remains of an unpacking or a deletion that was cut off.</summary>
        public static void CleanUp(string root)
        {
            foreach (string pattern in new[] { ".unpack-*", ".delete-*" })
            {
                try { foreach (string dir in Directory.GetDirectories(root, pattern)) RemoveFolder(dir); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal enum Phase { Download, Wait, Check, Unpack, Finish }

    /// <summary>Download, check and unpack one version, on a thread of its own. The window reads the numbers.</summary>
    internal sealed class InstallJob
    {
        public readonly Release Release;
        public readonly string Root;
        public volatile Phase Phase;
        public volatile int WaitSeconds;
        public long Done, Total; double speed;
        public LauncherException Error;
        public bool Stopped;
        public event Action Finished;                                       // on the job's thread

        readonly CancellationTokenSource stop = new CancellationTokenSource();
        volatile bool discard;
        Thread thread;

        public InstallJob(Release release, string root) { Release = release; Root = root; Total = release.Size; Done = PartialSize(root, release); }

        public double Speed { get { return Phase == Phase.Download ? Interlocked.CompareExchange(ref speed, 0, 0) : 0; } }
        public bool CanPause { get { return Phase == Phase.Download || Phase == Phase.Wait; } }

        static string DownloadFolder(string root) { return Path.Combine(root, ".download"); }
        /// <summary>The checksum is part of the name: when the file on the server is replaced, the old piece is not continued.</summary>
        static string PartPath(string root, Release r)
        {
            string mark = r.Digest != null ? r.Digest.Substring(0, 12) : r.Size.ToString();
            return Path.Combine(DownloadFolder(root), r.Label + "-" + mark + Path.GetExtension(r.FileName) + ".part");
        }

        public static long PartialSize(string root, Release r)
        {
            try { var f = new FileInfo(PartPath(root, r)); return f.Exists ? Math.Min(f.Length, r.Size) : 0; }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }

        public static void Discard(string root, Release r)
        {
            try
            {
                File.Delete(PartPath(root, r));
                if (Directory.GetFileSystemEntries(DownloadFolder(root)).Length == 0) Directory.Delete(DownloadFolder(root));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Removes pieces of downloads that no version in the list can use any more.</summary>
        public static void Sweep(string root, List<Release> releases)
        {
            try
            {
                foreach (string file in Directory.GetFiles(DownloadFolder(root), "*.part"))
                    if (!releases.Exists(delegate(Release r) { return string.Equals(PartPath(root, r), file, StringComparison.OrdinalIgnoreCase); })) File.Delete(file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

#if TEST
        internal static string TestPart(string root, Release r) { return PartPath(root, r); }
        internal void TestSpeed(double value) { speed = value; }
#endif

        public void Start() { thread = new Thread(Run) { IsBackground = true, Name = "install" }; thread.Start(); }

        /// <summary>Stops the work. Without "discard" the downloaded part stays for later.</summary>
        public void Stop(bool discard) { this.discard = discard; stop.Cancel(); }

        public bool Wait(int milliseconds) { return thread.Join(milliseconds); }

        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

        void Run()
        {
            SetThreadExecutionState(0x80000001);                            // the computer does not fall asleep in the middle
            try { Install(); }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested) Stopped = true;
                else Error = LauncherException.From(e);
                if (Error != null && (Error.Kind == Failure.Archive || Error.Kind == Failure.NoGame)) Discard(Root, Release);     // of no use, do not offer to go on with it
            }
            finally { SetThreadExecutionState(0x80000000); }
            if (Stopped && discard) Discard(Root, Release);
            var f = Finished; if (f != null) f();
        }

        void Install()
        {
            var cancel = stop.Token;
            string part = PartPath(Root, Release), folder = DownloadFolder(Root), temp = Path.Combine(Root, ".unpack-" + Release.Label);
            if (!Directory.Exists(folder)) { Directory.CreateDirectory(folder); File.SetAttributes(folder, FileAttributes.Hidden | FileAttributes.Directory); }
            long have = PartialSize(Root, Release);
            // The archive and the unpacked game lie side by side for a while; unpacked it is up to a third larger.
            Disk.Need(Root, Release.Size - have + (long)(Release.Size * 1.35));

            Total = Release.Size; Phase = Phase.Download;
            var loader = new Downloader();
            loader.Progress = delegate(long at, double s) { Interlocked.Exchange(ref Done, at); Interlocked.Exchange(ref speed, s); Phase = Phase.Download; };
            loader.Waiting = delegate(int seconds) { WaitSeconds = seconds; Phase = Phase.Wait; };
            loader.Run(Release, part, cancel);

            Interlocked.Exchange(ref Done, 0); Phase = Phase.Check;
            if (Release.Digest != null && Downloader.Sha256(part, delegate(long at) { Interlocked.Exchange(ref Done, at); }, cancel) != Release.Digest)
            {
                Discard(Root, Release);
                throw new LauncherException(Failure.Damaged, "the checksum does not match");
            }

            Interlocked.Exchange(ref Done, 0); Phase = Phase.Unpack;
            Versions.RemoveFolder(temp);
            try
            {
                Directory.CreateDirectory(temp);
                File.SetAttributes(temp, FileAttributes.Hidden | FileAttributes.Directory);
                Unpack(part, temp, cancel);
                Phase = Phase.Finish;
                string game = FindGame(temp), target = Versions.FolderOf(Root, Release.Label);
                if (Directory.Exists(target)) Move(target, target + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss"));   // something without the game in it: put aside, not deleted
                Move(game, target);
                File.SetAttributes(target, FileAttributes.Directory);
            }
            finally { try { Versions.RemoveFolder(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            Discard(Root, Release);
        }

        void Unpack(string archive, string to, CancellationToken cancel)
        {
            Action<long> progress = delegate(long n) { Interlocked.Add(ref Done, n); };
            if (Release.FileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
            {
                using (var z = new SevenZipArchive(archive))
                {
                    Total = z.UnpackedSize; Disk.Need(Root, z.UnpackedSize + (32 << 20));
                    z.Extract(SafePath.Long(to), cancel, progress);
                }
                return;
            }
            using (var zip = ZipFile.OpenRead(archive))
            {
                long size = 0; foreach (var e in zip.Entries) size += e.Length;
                Total = size; Disk.Need(Root, size + (32 << 20));
                string target = SafePath.Long(to); var buffer = new byte[1 << 17];
                foreach (var e in zip.Entries)
                {
                    string path = SafePath.Inside(target, e.FullName);
                    if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(path); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    long written = 0; int n;
                    using (var from = e.Open())
                    using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            TestHooks.BeforeWrite(n);
                            file.Write(buffer, 0, n); written += n; progress(n);
                        }
                    if (written != e.Length) throw new BadArchiveException("a file has a wrong length");
                    File.SetLastWriteTimeUtc(path, e.LastWriteTime.UtcDateTime);
                }
            }
        }

        static string FindGame(string folder)
        {
            if (File.Exists(Path.Combine(folder, "DeepSignal.exe"))) return folder;
            foreach (string dir in Directory.GetDirectories(folder)) if (File.Exists(Path.Combine(dir, "DeepSignal.exe"))) return dir;
            throw new LauncherException(Failure.NoGame, "no DeepSignal.exe in the archive");
        }

        static void Move(string from, string to)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { Directory.Move(SafePath.Long(from), SafePath.Long(to)); return; }
                catch (IOException) { if (attempt > 20) throw; }
                catch (UnauthorizedAccessException) { if (attempt > 20) throw; }
                Thread.Sleep(500);                                          // a virus scanner looks through new files first
            }
        }
    }

    /// <summary>Replaces the launcher itself with a newer one.</summary>
    internal static class SelfUpdate
    {
        static string Old { get { return App.ExePath + ".old"; } }

        public static bool IsNewer(Release r)
        {
            Version own; string label;
            return r != null && r.Digest != null && ReleaseList.ParseVersion(App.Version, out own, out label) && r.Number > own;
        }

        public static void RemoveOld()
        {
            for (int i = 0; i < 10 && File.Exists(Old); i++)
            {
                try { File.Delete(Old); }
                catch (IOException) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { Thread.Sleep(300); }
            }
        }

        /// <summary>Loads the new exe beside the old one and swaps them; a running exe can be renamed, but not overwritten.</summary>
        public static void Run(Release r, CancellationToken cancel)
        {
            string fresh = App.ExePath + ".new";
            File.Delete(fresh);
            new Downloader().Run(r, fresh, cancel);
            if (Downloader.Sha256(fresh, delegate { }, cancel) != r.Digest) { File.Delete(fresh); throw new LauncherException(Failure.Damaged, "the checksum does not match"); }
            File.Delete(Old);
            File.Move(App.ExePath, Old);
            try { File.Move(fresh, App.ExePath); }
            catch { File.Move(Old, App.ExePath); throw; }
        }
    }
}
