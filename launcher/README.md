# Лаунчер «Сигналу»

![Вікно лаунчера](docs/launcher_uk.jpg)

Один файл `DeepSignalLauncher.exe`. Показує версії гри з розділу Releases, завантажує вибрану, перевіряє, розпаковує й запускає. Нічого встановлювати не треба, права адміністратора теж не потрібні. Працює на Windows 10 (від 1809) і 11, 64-bit.

## Для гравця
- **Перший запуск.** Лаунчер не має цифрового підпису, тому Windows може показати синє вікно «Windows захистила ваш ПК». Натисни «Докладніше» → «Однаково запустити».
- **Завантаження** можна поставити на паузу, закрити лаунчер або вимкнути комп'ютер: наступного разу воно продовжиться з того самого місця.
- **Місце на диску:** для однієї версії треба приблизно 3,5 ГБ, поки вона встановлюється, і 1,7 ГБ після того.
- **Де лежить гра:** `%LOCALAPPDATA%\Programs\DeepSignal`. Іншу теку можна вибрати внизу вікна. Якщо поруч із лаунчером уже є тека `DeepSignal 1.5.0`, він користується нею.
- **Збереження** лаунчер не чіпає, навіть коли видаляє версію гри.
- **Що надсилається:** лише запити по список версій і файли, з назвою `DeepSignal-Launcher`. Статистики немає.

## Як зібрати
```
powershell -ExecutionPolicy Bypass -File build.ps1
```
Готовий файл з'явиться в `bin`. Потрібен лише .NET Framework 4, який уже є у Windows.

## Звідки беруться версії
Репозиторій записаний в одному місці, у файлі `source.txt` (`власник/назва`). Для разової збірки можна написати `build.ps1 -Repository власник/назва`. Без перезбирання його замінює файл `launcher.json` поруч з exe:
```json
{ "repository": "власник/назва" }
```

## Яким має бути реліз
- Репозиторій публічний, реліз не чернетка.
- Тег `v1.5.0` (дві-чотири цифрові частини; можна `v1.6.0-beta`). Реліз із позначкою pre-release видно як тестовий, новим він не вважається.
- Рівно один архів гри: назва починається з `DeepSignal`, закінчується на `.7z` або `.zip`, лише латинські літери, цифри, `.`, `_`, `-`. Картинки поруч не заважають.
- В архіві одна тека, у ній `DeepSignal.exe`.
- Метод стиснення 7z: LZMA2, LZMA або без стиснення, з фільтром BCJ чи без. BCJ2, PPMd, паролі й томи не підтримуються. Архів, зроблений засобом Windows 11, підходить:
  ```
  tar --format 7zip --options 7zip:compression=lzma2 -cf DeepSignal_Windows_1.5.0.7z "DeepSignal 1.5.0"
  ```
- Опис релізу лаунчер показує як новини. Розділ «Як запустити» він пропускає.
- GitHub сам додає до файлу SHA-256, за ним лаунчер перевіряє завантажене.

### Нова версія самого лаунчера
1. Зміни `Version` у `src/Settings.cs` і збери.
2. Зроби реліз із тегом `launcher-v1.1.0` і файлом `DeepSignalLauncher.exe`. Зніми з нього позначку «Latest».

Старі лаунчери побачать його й запропонують оновитися.

## Перевірка
`build.ps1 -Test` збирає `DeepSignalLauncher.Test.exe` з додатковими командами: встановлення без вікна, «повний диск», картинки всіх станів вікна. Список у `src/Test.cs`. Людям цю збірку не давай. Для власного сервера в `launcher.json` можна вказати `{ "releasesUrl": "http://127.0.0.1:8000/releases" }`.

---

# Deep Signal launcher

![The launcher's window](docs/launcher_en.jpg)

One file, `DeepSignalLauncher.exe`. It lists the versions of the game from Releases, downloads the chosen one, checks, unpacks and starts it. No installation, no administrator rights. Windows 10 (1809 or later) and 11, 64-bit.

## For players
- **First start.** The launcher has no digital signature, so Windows may show "Windows protected your PC". Choose "More info" → "Run anyway".
- **Downloads** can be paused, and survive closing the launcher or switching off the computer: next time they go on from the same place.
- **Disk space:** about 3.5 GB while one version is being installed, 1.7 GB afterwards.
- **Where the game is kept:** `%LOCALAPPDATA%\Programs\DeepSignal`. Another folder can be chosen at the bottom of the window. If a folder like `DeepSignal 1.5.0` already lies beside the launcher, that place is used.
- **Saves** are never touched, not even when a version is deleted.
- **What is sent:** only requests for the list and the files, with the name `DeepSignal-Launcher`. No statistics.

## Building
```
powershell -ExecutionPolicy Bypass -File build.ps1
```
The result is in `bin`. Only .NET Framework 4 is needed, and Windows already has it.

## Where the versions come from
The repository is written in one place, `source.txt` (`owner/name`). `build.ps1 -Repository owner/name` replaces it for one build. Without a new build, a file `launcher.json` beside the exe replaces it: `{ "repository": "owner/name" }`.

## What a release must look like
- A public repository; the release is not a draft.
- A tag like `v1.5.0` (two to four numbers; `v1.6.0-beta` is allowed). A pre-release is shown as a test version and is never "new".
- Exactly one archive of the game: the name begins with `DeepSignal`, ends with `.7z` or `.zip`, and has only Latin letters, digits, `.`, `_`, `-`. Pictures beside it do no harm.
- One folder in the archive, with `DeepSignal.exe` in it.
- 7z methods: LZMA2, LZMA or stored, with or without the BCJ filter. Not supported: BCJ2, PPMd, passwords, volumes. The `tar` command above makes a suitable archive on Windows 11.
- The release text is shown as news. A section called "How to run" is left out.
- GitHub adds a SHA-256 to each file; the launcher checks the download against it.

**A new launcher:** change `Version` in `src/Settings.cs`, build, and publish a release with the tag `launcher-v1.1.0` and the file `DeepSignalLauncher.exe`, not marked "Latest". Older launchers will offer it.

**Testing:** `build.ps1 -Test` makes `DeepSignalLauncher.Test.exe` with extra commands, listed in `src/Test.cs`. Do not give that build to people.
