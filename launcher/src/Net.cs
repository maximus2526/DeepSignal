using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Threading;

namespace DeepSignalLauncher
{
    internal enum Failure { None, NoInternet, Server, Secure, Busy, Gone, Space, Damaged, Archive, Folder, InUse, NoGame, Start, Other }

    /// <summary>A trouble the launcher can explain in plain words.</summary>
    internal sealed class LauncherException : Exception
    {
        public readonly Failure Kind;
        /// <summary>Busy: minutes to wait. Space: bytes that are missing.</summary>
        public readonly long Amount;
        public LauncherException(Failure kind, string message, long amount = 0) : base(message) { Kind = kind; Amount = amount; }

        public static LauncherException From(Exception e)
        {
            var own = e as LauncherException; if (own != null) return own;
            var web = e as WebException; if (web != null) return FromWeb(web);
            if (e is BadArchiveException || e is InvalidDataException) return new LauncherException(Failure.Archive, e.Message);
            if (Disk.IsFull(e)) return new LauncherException(Failure.Space, e.Message);
            if (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException) return new LauncherException(Failure.Folder, e.Message);
            return new LauncherException(Failure.Other, e.GetType().Name + ": " + e.Message);
        }

        static LauncherException FromWeb(WebException e)
        {
            var r = e.Response as HttpWebResponse;
            if (r != null)
            {
                int code = (int)r.StatusCode;
                if (code == 404 || code == 410) return new LauncherException(Failure.Gone, "HTTP " + code);
                if (code == 429 || (code == 403 && r.Headers["X-RateLimit-Remaining"] == "0"))
                {
                    long until, wait = 60; string after = r.Headers["Retry-After"];
                    if (long.TryParse(after, out until)) wait = until / 60 + 1;
                    else if (long.TryParse(r.Headers["X-RateLimit-Reset"], out until)) wait = (until - (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds) / 60 + 1;
                    return new LauncherException(Failure.Busy, "HTTP " + code, Math.Max(1, Math.Min(wait, 60)));
                }
                return new LauncherException(Failure.Server, "HTTP " + code);
            }
            bool online = true;
            try { online = NetworkInterface.GetIsNetworkAvailable(); } catch (NetworkInformationException) { }
            if (!online || e.Status == WebExceptionStatus.NameResolutionFailure || e.Status == WebExceptionStatus.ProxyNameResolutionFailure) return new LauncherException(Failure.NoInternet, e.Message);
            if (e.Status == WebExceptionStatus.TrustFailure || e.Status == WebExceptionStatus.SecureChannelFailure) return new LauncherException(Failure.Secure, e.Message);
            return new LauncherException(Failure.Server, e.Message);
        }
    }

    internal static class Http
    {
        /// <summary>Nothing but the address and the launcher's name is sent: no cookies, no identifiers.</summary>
        public static HttpWebRequest Create(string url)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = App.UserAgent; r.Timeout = 20000; r.ReadWriteTimeout = 30000; r.KeepAlive = false; r.MaximumAutomaticRedirections = 5;
            return r;
        }
    }

    /// <summary>Speed over the last seconds.</summary>
    internal sealed class SpeedMeter
    {
        readonly Queue<KeyValuePair<double, long>> samples = new Queue<KeyValuePair<double, long>>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        double last = -1;

        public double Add(long position)
        {
            double now = clock.Elapsed.TotalSeconds;
            if (now - last >= 0.2) { samples.Enqueue(new KeyValuePair<double, long>(now, position)); last = now; }
            while (samples.Count > 2 && now - samples.Peek().Key > 6) samples.Dequeue();
            var first = samples.Peek();
            return now - first.Key < 0.5 ? 0 : (position - first.Value) / (now - first.Key);
        }
    }

    /// <summary>Loads one file into "path" and goes on from where that file ends.</summary>
    internal sealed class Downloader
    {
        static readonly int[] Pauses = { 1, 2, 4, 8, 15, 30, 30, 30 };      // seconds between attempts that brought nothing
        public Action<long, double> Progress = delegate { };
        public Action<int> Waiting = delegate { };                          // the connection broke; next attempt in so many seconds

        public void Run(Release release, string path, CancellationToken cancel)
        {
            int failures = 0;
            var meter = new SpeedMeter();
            using (var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1 << 16))
            {
                if (file.Length > release.Size) file.SetLength(0);
                while (file.Length < release.Size)
                {
                    long before = file.Length;
                    try { Attempt(release, file, meter, cancel); }
                    catch (Exception e)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (Disk.IsFull(e)) throw;
                        bool network = e is WebException || e is ConnectionLostException;
                        if (!network) throw;
                        var known = LauncherException.From(e is WebException ? e : new LauncherException(Failure.Server, e.Message));
                        if (known.Kind == Failure.Gone || known.Kind == Failure.Busy || known.Kind == Failure.Secure) throw known;
                        failures = file.Length > before ? 0 : failures + 1;
                        if (failures >= Pauses.Length) throw known;
                        for (int left = Pauses[failures]; left > 0; left--)
                        {
                            Waiting(left);
                            if (cancel.WaitHandle.WaitOne(1000)) cancel.ThrowIfCancellationRequested();
                        }
                    }
                }
                file.Flush(true);
            }
        }

        sealed class ConnectionLostException : Exception { public ConnectionLostException(string m) : base(m) { } }

        void Attempt(Release release, FileStream file, SpeedMeter meter, CancellationToken cancel)
        {
            var request = Http.Create(release.Url);
            long at = file.Length;
            if (at > 0) request.AddRange(at);
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (at > 0 && response.StatusCode != HttpStatusCode.PartialContent) { file.SetLength(0); at = 0; }     // the server cannot continue: begin again
                if (at > 0)
                {
                    string range = response.Headers["Content-Range"] ?? "";
                    if (!range.StartsWith("bytes " + at + "-")) throw new ConnectionLostException("the server sent another part");
                }
                if (response.ContentLength >= 0 && response.ContentLength != release.Size - at) { file.SetLength(0); throw new LauncherException(Failure.Damaged, "the file on the server has another size"); }
                file.Position = at;
                var buffer = new byte[1 << 17];
                using (var stream = response.GetResponseStream())
                    while (at < release.Size)
                    {
                        int n;
                        try { n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, release.Size - at)); }
                        catch (IOException e) { throw new ConnectionLostException(e.Message); }
                        catch (ObjectDisposedException e) { throw new ConnectionLostException(e.Message); }
                        cancel.ThrowIfCancellationRequested();
                        if (n <= 0) throw new ConnectionLostException("the server closed the connection too early");
                        TestHooks.BeforeWrite(n);
                        file.Write(buffer, 0, n); at += n;
                        Progress(at, meter.Add(at));
                    }
            }
        }

        public static string Sha256(string path, Action<long> progress, CancellationToken cancel)
        {
            using (var sha = new SHA256Cng())
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            {
                var buffer = new byte[1 << 20]; long done = 0; int n;
                while ((n = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, null, 0); done += n; progress(done);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
