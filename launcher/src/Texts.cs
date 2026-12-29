using System;
using System.Globalization;

namespace DeepSignalLauncher
{
    /// <summary>All words of the launcher, Ukrainian and English side by side.</summary>
    internal static class T
    {
        public static bool Ukrainian;
        static string L(string uk, string en) { return Ukrainian ? uk : en; }
        static CultureInfo Culture { get { return CultureInfo.GetCultureInfo(Ukrainian ? "uk-UA" : "en-GB"); } }

        public static string WindowTitle { get { return L("Сигнал", "Deep Signal"); } }
        public static string Tagline { get { return L("Симулятор пошуку з металошукачем · Україна", "Metal detecting simulator · Ukraine"); } }
        public static string OtherLanguage { get { return L("English", "Українська"); } }
        public static string Minimize { get { return L("Згорнути", "Minimise"); } }
        public static string Close { get { return L("Закрити", "Close"); } }

        public static string Download { get { return L("Завантажити", "Download"); } }
        public static string Play { get { return L("Грати", "Play"); } }
        public static string Resume { get { return L("Продовжити завантаження", "Continue download"); } }
        public static string Update { get { return L("Оновити", "Update"); } }
        public static string Again { get { return L("Спробувати ще раз", "Try again"); } }
        public static string Running { get { return L("Гра запущена", "The game is running"); } }
        public static string Loading { get { return L("Дивлюся, які є версії…", "Looking for versions…"); } }
        public static string NoVersions { get { return L("На сервері ще немає жодної версії", "There are no versions on the server yet"); } }
        public static string Version(string v) { return L("Версія ", "Version ") + v; }
        public static string PlayOld(string v) { return L("Грати в " + v + " без оновлення", "Play " + v + " without updating"); }
        public static string PartOf(long done, long total) { return L("Уже є " + Size(done) + " з " + Size(total), Size(done) + " of " + Size(total) + " already here"); }
        public static string WaitForOther(string v) { return L("Спершу закінчиться завантаження " + v, "Waits until " + v + " is ready"); }

        public static string Pause { get { return L("Пауза", "Pause"); } }
        public static string Cancel { get { return L("Скасувати", "Cancel"); } }
        public static string Downloading(string v) { return L("Завантажую ", "Downloading ") + v; }
        public static string Checking(string v) { return L("Перевіряю файл ", "Checking the file ") + v; }
        public static string Unpacking(string v) { return L("Розпаковую ", "Unpacking ") + v; }
        public static string Finishing { get { return L("Ще мить…", "One moment…"); } }
        public static string Reconnect(int s) { return L("Зв'язок обірвався. Пробую ще раз за " + s + " с", "The connection broke. Next try in " + s + " s"); }
        public static string Amount(long done, long total) { return Size(done) + L(" з ", " of ") + Size(total); }
        public static string PerSecond(double speed) { return Size((long)speed) + L("/с", "/s"); }

        public static string Left(double seconds)
        {
            if (seconds > 359999) return "";
            int s = (int)Math.Ceiling(seconds);
            string t = s < 60 ? s + L(" с", " s")
                : s < 3600 ? s / 60 + L(" хв ", " min ") + (s < 600 ? s % 60 + L(" с", " s") : "")
                : s / 3600 + L(" год ", " h ") + s % 3600 / 60 + L(" хв", " min");
            return L("ще ", "") + t.Trim() + L("", " left");
        }

        public static string Size(long bytes)
        {
            if (bytes >= 999500000) return (bytes / 1e9).ToString("0.00", Culture) + L(" ГБ", " GB");
            if (bytes >= 10000000) return (bytes / 1e6).ToString("0", Culture) + L(" МБ", " MB");
            if (bytes >= 100000) return (bytes / 1e6).ToString("0.0", Culture) + L(" МБ", " MB");
            return (bytes / 1e3).ToString("0", Culture) + L(" КБ", " KB");
        }

        public static string Date(DateTime utc) { return utc == DateTime.MinValue ? "" : utc.ToLocalTime().ToString("d MMMM yyyy", Culture); }

        public static string VersionsTitle { get { return L("ВЕРСІЇ", "VERSIONS"); } }
        public static string Newest { get { return L("НОВА", "NEW"); } }
        public static string Test { get { return L("ТЕСТОВА", "TEST"); } }
        public static string Installed { get { return L("встановлено", "installed"); } }
        public static string Partly { get { return L("завантажено частково", "partly downloaded"); } }
        public static string NoNotes { get { return L("Опису цієї версії немає.", "This version has no description."); } }
        public static string OnlyHere { get { return L("Ця версія є на твоєму комп'ютері, але в списку на сервері її немає.", "This version is on your computer, but not in the list on the server."); } }
        public static string OpenFolder { get { return L("Відкрити теку", "Open folder"); } }
        public static string DeleteVersion { get { return L("Видалити", "Delete"); } }
        public static string Deleting { get { return L("Видаляю…", "Deleting…"); } }
        public static string GamesFolder { get { return L("Тека ігор:", "Games folder:"); } }
        public static string Change { get { return L("Змінити", "Change"); } }
        public static string PickFolder { get { return L("Де зберігати гру?", "Where should the game be kept?"); } }
        public static string Offline { get { return L("Сервер зараз недоступний. Це список з минулого разу.", "The server cannot be reached now. This is the last known list."); } }

        public static string NewLauncher(string v) { return L("Є новий лаунчер " + v, "New launcher " + v); }
        public static string UpdateLauncher { get { return L("Оновити лаунчер", "Update the launcher"); } }
        public static string UpdatingLauncher { get { return L("Оновлюю лаунчер…", "Updating the launcher…"); } }

        public static string AskDelete(string v) { return L("Видалити версію " + v + "?", "Delete version " + v + "?"); }
        public static string AskDeleteText(string size) { return L("Звільниться " + size + ". Збереження гри лишаться, а версію можна буде завантажити знову.", "This frees " + size + ". Your saves stay, and the version can be downloaded again."); }
        public static string AskCancel { get { return L("Скасувати завантаження?", "Cancel the download?"); } }
        public static string AskCancelText(string size) { return L("Завантажені " + size + " зникнуть. Щоб продовжити пізніше, натисни «Пауза».", "The " + size + " already here will be lost. To go on later, use Pause."); }
        public static string AskCancelUnpack { get { return L("Гра ще не готова. Завантажений файл теж буде видалено.", "The game is not ready yet. The downloaded file will be deleted too."); } }
        public static string Keep { get { return L("Ні, лишити", "No, keep it"); } }
        public static string YesDelete { get { return L("Так, видалити", "Yes, delete"); } }
        public static string YesCancel { get { return L("Так, скасувати", "Yes, cancel"); } }

        /// <summary>What went wrong and what to do about it.</summary>
        public static string Error(LauncherException e)
        {
            switch (e.Kind)
            {
                case Failure.NoInternet: return L("Немає інтернету. Перевір з'єднання і спробуй ще раз.", "No internet. Check the connection and try again.");
                case Failure.Server: return L("Сервер не відповідає. Спробуй ще раз трохи пізніше.", "The server does not answer. Try again a little later.");
                case Failure.Secure: return L("Не вдалося встановити захищений зв'язок. Перевір дату й час на комп'ютері.", "No secure connection. Check the date and time of the computer.");
                case Failure.Busy: return L("Забагато запитів до сервера. Спробуй за " + e.Amount + " хв.", "Too many requests to the server. Try again in " + e.Amount + " min.");
                case Failure.Gone: return L("На сервері цього вже немає. Спробуй пізніше або попроси новий лаунчер.", "The server does not have this any more. Try later or ask for a new launcher.");
                case Failure.Space: return e.Amount > 0
                    ? L("Мало місця на диску: бракує " + Size(e.Amount) + ". Звільни місце або вибери іншу теку.", "Not enough disk space: " + Size(e.Amount) + " missing. Free some space or choose another folder.")
                    : L("На диску закінчилося місце. Звільни його або вибери іншу теку.", "The disk is full. Free some space or choose another folder.");
                case Failure.Damaged: return L("Файл завантажився пошкодженим, тож його видалено. Завантаж ще раз.", "The file arrived damaged, so it was deleted. Download it again.");
                case Failure.Archive: return L("Не вдалося розпакувати архів: він пошкоджений або незнайомого виду.", "The archive cannot be unpacked: it is damaged or of an unknown kind.");
                case Failure.NoGame: return L("В архіві немає гри. Спробуй іншу версію.", "There is no game in the archive. Try another version.");
                case Failure.Folder: return L("Не вдалося записати в теку ігор. Вибери іншу теку.", "Cannot write to the games folder. Choose another one.");
                case Failure.InUse: return L("Файли цієї версії зайняті. Закрий гру та її теку і спробуй ще раз.", "The files of this version are in use. Close the game and its folder and try again.");
                case Failure.Start: return L("Гра не запустилася. Видали цю версію і завантаж її знову.", "The game did not start. Delete this version and download it again.");
                default: return L("Щось пішло не так: ", "Something went wrong: ") + e.Message;
            }
        }
    }
}
