# Sirc Downloader: guide

[Italiano](GUIDA.md)

It downloads files with many connections at once, resumes from where it stopped and takes over downloads from the browser. No services, ads or torrents.

## Starting

**With the installer:** open it, press **Install** and the program starts. You will find it in the Start menu. To remove it, use Windows settings, under **Installed apps**: the download list stays, unless you ask to delete it. Downloaded files are never touched.

**Without the installer:** open `app\Downloader.exe`. To remove it, just delete the folder, after turning off **Start with Windows** in the settings if you had turned it on.

In both cases the download list and the settings are in the `dati` folder, next to the program.

When you close the window, the program stays in the notification area, next to the clock. To really exit: right-click the icon, **Exit**.

To use little memory, the windows do not use the graphics card. If they feel slow on a very large screen, turn on **Draw windows with the graphics card** in **Settings**, **App** tab.

## Language

The program is in Italian if Windows is in Italian, otherwise in English. You can choose in **Settings**, **App** tab: it changes right away. Numbers and dates follow the language.

The browser extension is in Italian only for now: this guide gives the names of its buttons with their translation.

## Sleep

While a download is running, the PC does not go to sleep for inactivity. The screen can turn off. When the downloads finish or are paused, everything goes back to normal. In **Settings**, **Power** tab, you can change this:

- **Keep the PC awake during downloads:** the main option.
- **On battery too:** if you turn it off, on battery the PC sleeps as usual.
- **During long waits too:** if you turn it off, after 10 minutes without receiving data (network down, site not responding) the PC can go to sleep.

If you put the PC to sleep yourself, it still sleeps. When it wakes up, downloads continue from where they were.

## Taskbar

The taskbar icon shows the overall progress. It turns red if a download needs you, and goes back to normal when you look at the window.

## Updating

Press **?** at the top right (or F1): you see the installed version, the latest one available and what's new. **Update now** downloads the new version, checks its signature, installs it and opens the program again. Running downloads continue from where they were. If the new version does not start, the previous one comes back.

After an update, if the notes mention the extension, reload it: in Chrome or Edge, with the circular arrow on the extensions page.

## Connecting Chrome or Edge

1. Open `chrome://extensions` (in Edge `edge://extensions`) and turn on **Developer mode**.
2. Press **Load unpacked** and choose the `estensioni\chrome` folder, inside the program or project folder. With the installer it is `%LOCALAPPDATA%\Programs\Sirc Downloader\estensioni\chrome`: paste this path into the folder window. Do not move it afterwards. Alternatively, there is `Estensione-Chrome-Edge-….zip` on the [Releases](https://github.com/notsirc/sirc-downloader/releases) page.
3. With the program open, press the lightning icon and then **Collega** (Connect).
4. Check that the 6-digit code is the same in both windows and accept.

From then on, downloads over 1 MB go to the program. If the program is closed, the browser downloads them as usual.

## Connecting Firefox

Version 140 or later is required.

1. Open the [extension page](https://addons.mozilla.org/firefox/addon/sirc-downloader/) in the Mozilla catalog and press **Add to Firefox**.
2. Connect it as in Chrome, from step 3.

Extension updates arrive on their own.

## Resuming downloads

- **Exit, crash, PC restart**: when the program opens again, running downloads continue on their own from where they were. Paused ones wait for you to press **Start**. A sudden interruption costs at most about 2 seconds of data.
- **Expired link**: the program first tries to renew it by itself. If that is not enough, press **Renew link**: open the page again and press the download again, or paste the new link. Before continuing, it compares the file with the pieces already downloaded.
- **Download left unfinished by another program**: **Import partial file**, for `.crdownload` or `.part` files.
- **Server that does not allow resuming**: the program tells you. After an interruption it has to read the file again from the beginning.

## Mirrors

A mirror is another site with the same file. You can paste more than one in **Add**, or add them to a running download with **Add mirror**. The program checks that the size and some samples match, then downloads from all of them together. If a site goes down, it continues with the others. If the main link does not respond from the very start, two mirrors that match each other are needed: with only one it cannot know whether it is the right file, so it waits and tells you. If you trust it, paste it in **Renew link**. It also uses the mirrors that the site itself declares, but never searches the web for more.

## How many connections

The default is 16, the maximum is 256. More connections only help if the site limits the speed of each one. Many servers refuse too many: in that case the program lowers the number by itself.

## Changing the name

1. Write the new name in `nome-app.txt`.
2. Exit the program and run `.\compila.ps1` in PowerShell 7.
3. Reload the extension in Chrome or Edge. Firefox needs a copy signed with your own account: see [estensioni/LEGGIMI.md](estensioni/LEGGIMI.md) (in Italian).

Downloads, settings and connected browsers stay.

## Limits to know

- **Mirrors and imported files are checked by sampling.** An almost identical file, different only in a spot far from the samples, can slip through and spoil the result. If the site publishes the hash (SHA-256, MD5…), paste it in **Advanced**: at the end the whole file is checked.
- No torrents, streaming video (HLS, DASH) or protected content.
- Submitted forms (`POST`) and files created by the page stay with the browser.

## Folders

| Folder | Content |
|---|---|
| `app` | The ready program and your data (`app\dati`) |
| `estensioni` | The browser extensions |
| `src` | The code, with the automatic tests in `Saetta.Collaudo` |
| `docs` | Architecture (in Italian) and images |
| `strumenti` | The .NET compiler, about 790 MB. Only needed to build: `app` works without it |

"Saetta" is the internal name of the code: it never appears in the program and should not be changed.
