# Sirc Downloader

[Leggi in italiano](README.it.md)

**Created by [notsirc](https://github.com/notsirc).** If you use or redistribute these files, the credit must be kept: see [License and credit](#license-and-credit).

A download manager for Windows that does one thing: download HTTP and HTTPS files quickly, without losing them along the way. It uses many connections at once, resumes from where it stopped and takes over downloads from the browser. No ads, accounts, telemetry or torrents.

![The main window during a download with 16 connections and three sources](docs/immagini/principale-scuro-en.png)

## What it does

- **Parallel downloads:** 16 connections per file, up to 256. When one finishes, it helps those left behind.
- **Resume:** after an exit, a crash, a restart or a network drop it continues from where it was. A sudden interruption costs at most about 2 seconds of data.
- **Expired links:** open the page again, press the download again and the program continues the file already started, after checking that it is the same one.
- **Mirrors:** it downloads the same file from several sites together, and continues if one goes down.
- **Extensions** for Chrome, Edge and Firefox: browser downloads go to the program. If it is closed, the browser downloads them as usual.
- **Imports** `.crdownload` and `.part` files left unfinished by other programs.
- **Keeps the PC awake** while it is downloading, and then lets it sleep. You can turn this off.
- **In English and Italian**, following the language of Windows. The browser extensions are in Italian only for now.

## Installation

It requires 64-bit Windows 11. It should also work on Windows 10, but this has not been tested. Download `Installa-Sirc-Downloader-….exe` from the [Releases](https://github.com/notsirc/sirc-downloader/releases) page and open it. It is installed only for your user, with no administrator rights.

The installer has no paid certificate, so Windows may show "Windows protected your PC": press **More info**, then **Run anyway**. Before that, you can compare its SHA-256 hash with the one on the release page:

```powershell
Get-FileHash .\Installa-Sirc-Downloader-1.3.0.exe
```

Then connect the browser: the steps are in the [guide](GUIDE.md).

## Updates

The **?** button at the top right shows the installed version and the latest one available, and lets you update. The program contacts GitHub only when you open that window. It installs an update only if its signature is valid; if the new version does not start, it puts the previous one back.

## Privacy

The program does not collect or send any data. The extensions talk only to the program, on the same PC. Cookies and full download addresses are saved encrypted with the Windows protection of your user.

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7. No other packages are downloaded.

```powershell
.\compila.ps1
```

The ready program is in `app`. The code, its comments and these documents are in Italian: [how it works inside](docs/ARCHITETTURA.md), [permissions of the extensions](estensioni/LEGGIMI.md).

## License and credit

Copyright © 2026 notsirc. Free software under the [GNU GPL version 3](LICENSE), without any warranty, with an additional term under section 7(b), written in [NOTICE.md](NOTICE.md).

You can use, modify and redistribute it. If you distribute the program, a part of it or a modified version, you must:

- **credit notsirc** in the README, with the link to this project;
- keep the same credit in the **?** window of the program;
- make the source code available under the same license and say what you changed.

If you write about it or offer it on a web page, please put the same credit there too:

```markdown
Based on [Sirc Downloader](https://github.com/notsirc/sirc-downloader) by notsirc
```

---

Made in Italy with ❤️ 🇮🇹
