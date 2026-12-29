using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DeepSignalLauncher
{
    internal static class Json
    {
        public static object Parse(string text) { return new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.DeserializeObject(text); }
        public static string Write(object value) { return new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Serialize(value); }

        public static object Get(object from, string key)
        {
            var d = from as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Text(object from, string key) { return Get(from, key) as string; }

        public static Dictionary<string, object> ReadFile(string path)
        {
            try { return Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }
    }

    internal static class App
    {
        public const string Version = "1.0.0";
        public const string UserAgent = "DeepSignal-Launcher";
        public static readonly string ExePath = Assembly.GetExecutingAssembly().Location;
        public static readonly string ExeFolder = Path.GetDirectoryName(ExePath);

        /// <summary>The launcher's own small files. The game keeps its saves elsewhere; the launcher never touches them.</summary>
        public static string Home
        {
            get
            {
#if TEST
                string test = Environment.GetEnvironmentVariable("DEEPSIGNAL_LAUNCHER_HOME");
                if (!string.IsNullOrEmpty(test)) return test;
#endif
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeepSignalLauncher");
            }
        }

        public static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
        public static string ResourceText(string name) { using (var r = new StreamReader(Resource(name), Encoding.UTF8)) return r.ReadToEnd(); }
    }

    /// <summary>
    /// Where the versions come from: "owner/name" of a public GitHub repository. Built in from source.txt.
    /// A file launcher.json beside the exe can replace it: { "repository": "owner/name" }.
    /// For tests it can also give the whole address: { "releasesUrl": "http://127.0.0.1:8000/releases" }.
    /// </summary>
    internal static class Source
    {
        public static string Repository { get; private set; }
        public static string ReleasesUrl { get; private set; }

        public static void Load()
        {
            Use(App.ResourceText("source.txt").Trim());
            var own = Json.ReadFile(Path.Combine(App.ExeFolder, "launcher.json"));
            if (own == null) return;
            Use(Json.Text(own, "repository"));
            string url = Json.Text(own, "releasesUrl");
            if (url != null && IsSafe(url)) ReleasesUrl = url;
        }

        static void Use(string repository)
        {
            if (repository == null || !Regex.IsMatch(repository, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")) return;
            Repository = repository;
            ReleasesUrl = "https://api.github.com/repos/" + repository + "/releases?per_page=100";
        }

        /// <summary>Only https; plain http is allowed for a server on this very computer.</summary>
        public static bool IsSafe(string url)
        {
            Uri u; return Uri.TryCreate(url, UriKind.Absolute, out u) && (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback));
        }
    }

    internal static class Settings
    {
        static string FilePath { get { return Path.Combine(App.Home, "settings.json"); } }
        public static string Folder;

        public static void Load()
        {
            var d = Json.ReadFile(FilePath);
            string language = Json.Text(d, "language");
            T.Ukrainian = language != null ? language == "uk" : SystemIsUkrainian();
            Folder = Json.Text(d, "folder");
            if (!string.IsNullOrEmpty(Folder) && Path.IsPathRooted(Folder)) return;
            // Games already lie beside the launcher: stay with them. Otherwise the usual place for programs of one user, which needs no administrator.
            Folder = Versions.Contains(App.ExeFolder) ? App.ExeFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeepSignal");
        }

        static bool SystemIsUkrainian() { return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "uk" || CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "uk"; }

        public static void Save()
        {
            var d = new Dictionary<string, object>();
            d["language"] = T.Ukrainian ? "uk" : "en"; d["folder"] = Folder;
            WriteSafely(FilePath, Json.Write(d));
        }

        /// <summary>Settings and the saved list are a comfort: when they cannot be written, the launcher still works.</summary>
        public static void WriteSafely(string path, string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path + ".new", text, new UTF8Encoding(false));
                File.Copy(path + ".new", path, true); File.Delete(path + ".new");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
