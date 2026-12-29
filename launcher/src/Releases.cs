using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DeepSignalLauncher
{
    internal sealed class Release
    {
        public string Tag, Label, Notes, Url, FileName, Digest, Page;
        public Version Number;
        public DateTime Published;
        public long Size;
        public bool IsTest;
    }

    internal sealed class ReleaseList
    {
        /// <summary>The game's versions, newest first.</summary>
        public readonly List<Release> Games = new List<Release>();
        /// <summary>The newest launcher (a release with the tag launcher-v1.2.3), or null.</summary>
        public Release Launcher;

        static string CachePath { get { return Path.Combine(App.Home, "releases.json"); } }

        /// <summary>Asks the server. An unchanged list is not sent again (ETag).</summary>
        public static ReleaseList Fetch()
        {
            var cache = Json.ReadFile(CachePath);
            string saved = Json.Text(cache, "url") == Source.ReleasesUrl ? Json.Text(cache, "body") : null;
            string etag = saved != null ? Json.Text(cache, "etag") : null;
            try
            {
                var request = Http.Create(Source.ReleasesUrl);
                request.Accept = "application/vnd.github+json";
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                if (etag != null) request.Headers["If-None-Match"] = etag;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    var list = Parse(body);
                    var d = new Dictionary<string, object>();
                    d["url"] = Source.ReleasesUrl; d["etag"] = response.Headers["ETag"]; d["body"] = body;
                    Settings.WriteSafely(CachePath, Json.Write(d));
                    return list;
                }
            }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.NotModified) { r.Close(); return Parse(saved); }
                throw;
            }
        }

        /// <summary>The list from the last time, for work without the internet.</summary>
        public static ReleaseList FromCache()
        {
            var cache = Json.ReadFile(CachePath);
            string body = Json.Text(cache, "url") == Source.ReleasesUrl ? Json.Text(cache, "body") : null;
            try { return body == null ? new ReleaseList() : Parse(body); }
            catch (LauncherException) { return new ReleaseList(); }
        }

        public static ReleaseList Parse(string json)
        {
            object[] all;
            try { all = Json.Parse(json) as object[]; }
            catch (ArgumentException) { all = null; }
            catch (InvalidOperationException) { all = null; }
            if (all == null) throw new LauncherException(Failure.Server, "the list of versions is not JSON");

            var list = new ReleaseList();
            foreach (object item in all)
            {
                string tag = Json.Text(item, "tag_name");
                if (tag == null || true.Equals(Json.Get(item, "draft"))) continue;
                bool launcher = tag.StartsWith("launcher-v", StringComparison.OrdinalIgnoreCase);
                Version number; string label;
                if (!ParseVersion(launcher ? tag.Substring(9) : tag, out number, out label)) continue;
                var assets = Json.Get(item, "assets") as object[];
                if (assets == null) continue;
                foreach (object asset in assets)
                {
                    string file = Json.Text(asset, "name"), url = Json.Text(asset, "browser_download_url");
                    if (file == null || url == null || !Source.IsSafe(url)) continue;
                    if (!Regex.IsMatch(file, launcher ? @"^[\w.-]+\.exe$" : @"^DeepSignal[\w.-]*\.(7z|zip)$", RegexOptions.IgnoreCase)) continue;
                    string state = Json.Text(asset, "state");
                    if (state != null && state != "uploaded") continue;
                    var r = new Release { Tag = tag, Label = label, Number = number, FileName = file, Url = url, IsTest = true.Equals(Json.Get(item, "prerelease")) };
                    r.Size = Convert.ToInt64(Json.Get(asset, "size") ?? 0L, CultureInfo.InvariantCulture);
                    if (r.Size <= 0) continue;
                    r.Notes = Json.Text(item, "body") ?? ""; r.Page = Json.Text(item, "html_url");
                    string digest = Json.Text(asset, "digest");
                    if (digest != null && Regex.IsMatch(digest, "^sha256:[0-9a-fA-F]{64}$")) r.Digest = digest.Substring(7).ToLowerInvariant();
                    DateTime.TryParse(Json.Text(item, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out r.Published);
                    if (!launcher) list.Games.Add(r);
                    else if (!r.IsTest && (list.Launcher == null || r.Number > list.Launcher.Number)) list.Launcher = r;
                    break;
                }
            }
            list.Games.Sort(delegate(Release a, Release b) { int c = b.Number.CompareTo(a.Number); return c != 0 ? c : b.Published.CompareTo(a.Published); });
            return list;
        }

        /// <summary>v1.5.0, 1.5 or v1.6.0-beta; the label is what people see and what the folder is called.</summary>
        public static bool ParseVersion(string text, out Version number, out string label)
        {
            number = null; label = null;
            var m = Regex.Match(text, @"^[vV]?((\d{1,5})\.(\d{1,5})(\.(\d{1,5}))?(\.(\d{1,5}))?)((-[A-Za-z0-9.-]{0,30}[A-Za-z0-9])?)$");
            if (!m.Success) return false;
            Func<int, int> part = delegate(int i) { return m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0; };
            number = new Version(part(2), part(3), part(5), part(7));
            label = m.Groups[1].Value + m.Groups[8].Value;
            return true;
        }
    }
}
