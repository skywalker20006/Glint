<img src="Assets/Glint-256.png" width="96" alt="Glint's icon: a magnifying glass over a page on cherry-red acrylic">

# Glint

A fast, glassy launcher and menu bar for Windows 11, inspired by Spotlight on macOS.

- **Glint Search**: press a shortcut, type, hit Enter. Apps, files, maths, unit and currency conversions, and plain-English commands like *"turn off dark mode"* or *"open notepad and spotify"*.
- **Skyline**: a menu bar along the top of your screen with the time, what's playing on Spotify (with a live waveform), network speed, volume, Wi-Fi, Bluetooth, battery and notifications.

![Glint Search open under the Skyline menu bar](docs/screenshots/hero.png)

## Download

1. Go to **[Releases](../../releases)** and download `Glint-<version>-win-x64.zip`.
2. Unzip it and run **Glint.exe**. Nothing needs installing: Glint is a single, self-contained file.
3. The first time, Windows may show **"Windows protected your PC"**, because Glint isn't code-signed yet.
   Click **More info → Run anyway**.

The first time Glint starts, a short **welcome tour** shows Glint Search, Skyline and the dock, and lets you
turn each on or off. You can see it again from **Settings → General**.

Glint lives in the system tray. Put Glint.exe wherever you like to keep it (for example `C:\Apps\Glint`),
then turn on **Settings → General → Start Glint when I sign in** if you want it running all the time.

Glint's version is shown in **Settings → General**. Once a day it asks GitHub whether there's a newer release, and
if there is, it tells you once from the tray and links to the release page. Nothing is downloaded or installed
for you. Untick **Check automatically** in Settings to turn this off, or click **Check now** any time.

**Requirements:** 64-bit Windows 11. Windows 10 version 2004 or later should work, but isn't tested.

## Glint Search

Open it with **Ctrl + Alt + Space**. If that's taken on your PC, Glint picks the first free one of
Alt + Shift + Space, Ctrl + Shift + Space or Alt + Win + Space, and you can change it any time in Settings.

| Type | You get |
|---|---|
| `spot` | Apps, best match first. Apps you open often move up. |
| `report q3` | Files and folders, from Windows' own search index. |
| `> report` or `files report` | Only files and folders, with more of them. (`file` on its own still finds File Explorer.) |
| `chrome`, `budget.xlsx` | Open windows that match, to switch straight to them. |
| `:fire` or `emoji party` | Emoji, in colour. Enter copies one. |
| `close discord`, `kill chrome` | Closes a running app, after you confirm: normally (like its X) or forced. |
| `note buy milk`, `notes` | Saves a quick note; `notes` lists them and `notes milk` searches them. Enter copies one. |
| `(12.5 + 7) * 3^2`, `150 + 10%`, `sqrt(2)` | The answer. Enter copies it. |
| `5 km to mi`, `72 f in c`, `2 acres to perches` | Unit conversions (length, weight, volume, area, speed, time, data, temperature, energy, pressure, power). |
| `100 usd to lkr`, `€50` | Currency conversions with daily rates. |
| `turn off dark mode`, `volume 40`, `set brightness to 60` | Commands for the theme, volume, brightness, Wi-Fi, Bluetooth, media, timers and more. |
| `open notepad and spotify` | Opens several apps at once. |
| `shut down`, `restart` | Always asks you to confirm first. |

Partial commands show suggestions as you type (`set` → *Set volume to …*). On a file or app, press
**Tab** or **→** for more actions: Open with, Show in Explorer, Copy path, Run as administrator and so on.
You can exclude folders from file search in Settings.

Only want the menu bar? Turn off **Settings → Glint Search** (or untick it in the tray menu). Skyline keeps
running, and the shortcut is freed up for other apps.

| | |
|---|---|
| ![Maths: (12.5 + 7) * 3^2 = 175.5](docs/screenshots/search-math.png) | ![Currency: 100 USD to EUR](docs/screenshots/search-currency.png) |
| ![Units: 72 °F in °C](docs/screenshots/search-units.png) | ![Command: turn off dark mode](docs/screenshots/search-command.png) |
| ![Suggestions while typing "bright"](docs/screenshots/search-suggest.png) | ![More actions for Command Prompt](docs/screenshots/search-actions.png) |

## Skyline

A menu bar docked to the top of every monitor; maximised windows make room for it, just like the taskbar.
To keep it on your main monitor only, untick **Settings → Skyline → Show on every monitor**.

![Skyline, left: the Glint button and what's playing on Spotify](docs/screenshots/skyline-left.png)

![Skyline, right: network speed, volume, Bluetooth, Wi-Fi, battery, notifications, mascot and settings](docs/screenshots/skyline-right.png)

| | |
|---|---|
| ![Now playing pop-up with playback controls](docs/screenshots/skyline-media.png) | ![Sound pop-up with a volume slider](docs/screenshots/skyline-volume.png) |

- **Left:** a Glint button, and what's playing on Spotify: cover, song and a waveform that follows the real
  bass, mids and treble of the music, tinted with the album's colour. Click it for playback controls.
- **Middle:** date and time (click for the Windows calendar and notifications), and the weather: the
  temperature now, and a click for today and the next four days.
- **Right:** the optional Claude mascot, network speed (click for data used since your PC started), a
  microphone icon while an app is using your mic (click to mute it), volume (click for the main slider, a
  list of outputs to switch between speakers, headphones and monitors, and a slider for each app playing
  sound; scroll to adjust), Bluetooth, Wi-Fi and battery (click for Quick Settings), notifications and
  Glint's settings.

The weather comes from [Open-Meteo](https://open-meteo.com) (free, no account). Type your city in
**Settings → Skyline → Weather for**, or leave it empty to use your PC's location; only that place is sent.

Choose its material (Blur, Acrylic, Mica or Solid) and what it shows in **Settings → Skyline**, or turn it off.

![Glint Settings](docs/screenshots/settings.png)

## Dock (beta)

A macOS-style dock for your apps, on the bottom, left or right of your main screen. It's **off by default**:
turn it on in **Settings → Dock** or from the tray menu. The first time, it starts with the apps pinned to
your Windows taskbar.

- **Click** an app to open it, bring it forward, or minimise it if it's already in front. With several windows,
  each click steps to the next one. **Shift-click** or **middle-click** opens a new window.
- Running apps get **one dot per open window**, up to three (the name above the icon says how many past that). Ones you haven't kept in the dock sit after a divider, until they close.
- When an app **wants your attention** (a new message, a finished download, a waiting dialog), its icon bounces
  and its dots turn orange until you open it. A tucked-away dock peeks out so you see it.
- **Right-click** an app for its windows, *New window*, *Keep in Dock* / *Remove from Dock* and *Close window*.
  In Glint Search, an app's actions (**Tab**) also have *Keep in Dock*.
- **Drag** a kept app to move it, or drag it well away from the dock to remove it. **Drop** a program or
  shortcut on the dock to add it.
- **Folders and files** can be kept too: drop them on the dock, or use *Keep in Dock* on a file in Glint Search.
  They sit on the right, by the Downloads stack, and open with a click.
- **Widgets** sit on the left, before a divider: the **weather** (from the same place as Skyline's), and
  **now playing**, which follows whatever is playing (Spotify, a YouTube video in your browser, or any app in
  Windows' media controls) with previous, play / pause and next, and a **seek bar** you can click or drag to jump
  around the song or video. Click the card to jump to the app playing it. Between songs it stays, saying
  *Nothing playing*.
  On a side dock they shrink to small squares. Each can be turned off in **Settings → Dock**.
- The **Start** button on the left opens the Windows Start menu (right-click it for Glint Search). On the right
  are the **Downloads stack** (click it for your latest downloads; right-click one to show it in File Explorer)
  and the **Recycle Bin**.
- In **Settings → Dock**: position, icon size, how much icons magnify (or not at all), how it gets on with windows, and
  **Hide the Windows taskbar**.

How it gets on with windows (**Settings → Dock → With windows**):

| Choice | What happens |
|---|---|
| **Hide behind windows** (default) | Stays on top, and slides away while a window covers its spot, such as a maximised one. Touch that edge of the screen to bring it back over the window. |
| **Always show** | Always on top; windows can go underneath it. |
| **Make room** | Windows stop at the dock, like they do at the taskbar. |
| **Always hide** | Tucked away until the mouse touches that edge of the screen. |

**Hide the Windows taskbar** turns on the taskbar's own auto-hide and keeps it out of sight while the dock is
on. The Windows key still opens Start, but the taskbar's tray icons (the ones by the clock) can only be reached
with the dock off. Glint saves your taskbar's auto-hide setting first and puts it back when you turn this off,
turn the dock off or quit Glint, and on the next start if Glint ever closed unexpectedly.

The dock is built to stay light: it learns about windows opening and closing from Windows' own events
instead of checking on a timer (and, in *Hide behind windows*, only follows the app in front), and draws
nothing while it sits still. The seek bar only ticks, once a second, while something plays, and the Downloads
folder is only read when you open the stack. On the test PC the dock added about 5 MB of memory.

## Claude mascot (optional)

If you use [Claude Code](https://claude.com/claude-code), Skyline can show a small mascot that spins while
Claude is working and flashes the bar orange when Claude is done or needs you. Next to it, Skyline shows what
Claude is doing right now (*Running command*, *Searching the web*, *Awaiting permission*…) and for how long.
It's **off by default**.

With several sessions at once (a few terminals, or a terminal and the desktop app), Skyline shows the one
that matters most: a session waiting for your permission is never hidden behind one that's still thinking,
and a small **+1** says others are running. Click the mascot for every session, with its project, branch,
timer and where it runs (CLI, APP or IDE); click one to jump to its window. The same list has switches for
the timer and for playful thinking words (*Pondering*, *Noodling*) instead of a plain *Thinking*.

Turning it on in Settings adds a few hooks to Claude Code's settings file (`~/.claude/settings.json`), after
asking you. They tell Glint which tool Claude is using and when a turn starts and ends, which stays on your
PC in `%APPDATA%\Glint\claude`. Your prompts aren't stored, and nothing is sent anywhere. Your other
Claude Code settings and hooks are left as they are, a backup is saved first, and turning the mascot off
removes Glint's hooks again. It works with Claude Code (terminal, the desktop app's Code tab, editor
extensions), not with regular chats.

## Privacy

Glint has no accounts, no telemetry and no analytics.

- **Internet:** only to download exchange rates (from [ExchangeRate-API](https://www.exchangerate-api.com)),
  and when you choose *Search the web*, which opens your browser.
- **Spotify:** read from Windows' own media controls, so no Spotify login is needed.
- **Audio:** the waveform listens to what your speakers play, only while a song plays. It never uses the microphone.
- **Your data** stays on your PC, in `%AppData%\Glint`.

## Removing Glint

Open **Settings → Remove Glint from this PC**. That turns off start-at-sign-in, removes the Claude mascot's
hooks and deletes Glint's settings, then quits and shows you Glint.exe so you can delete it. If the dock was
hiding the taskbar, the taskbar comes back as Glint quits.

If you've already deleted Glint.exe:
1. Delete the folder `%AppData%\Glint`.
2. If Glint started with Windows, turn it off in **Task Manager → Startup apps**.
3. If you used the Claude mascot, remove the entries that run Glint.exe with `--glint-claude-hook` from
   `~/.claude/settings.json`.

## Building from source

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build -c Release
```

Then run `bin\Release\net9.0-windows\Glint.exe`.

### Making a release

```bash
dotnet publish -c Release -p:PublishProfile=GitHub
```

This makes a single self-contained `publish\Glint.exe` (about 170 MB, so it runs without .NET installed).
Zip it and attach the zip to a GitHub release (about 66 MB):

```powershell
Compress-Archive publish\Glint.exe publish\Glint-1.6.0-beta.2-win-x64.zip
```

**Betas.** Set a pre-release label in `Glint.csproj`, like `<Version>1.6.0-beta.1</Version>`, tag the release
`v1.6.0-beta.1`, and tick **Set as a pre-release** on GitHub. People on normal releases are never told about
it: their update check asks GitHub for the latest release, which skips pre-releases. Someone running a beta
is told about the next beta and about the final `v1.6.0`, which counts as newer than any of its betas.

The exe is deliberately not compressed internally: compression makes it smaller but roughly triples Glint's
memory use and slows the Claude hooks, so the zip does the shrinking instead.

### Command line

| Command | Does |
|---|---|
| `Glint.exe --background` | Starts in the tray without opening the launcher. |
| `Glint.exe --query "text"` | Opens the launcher with text already typed. |
| `Glint.exe --quit` | Closes the running Glint cleanly. |
| `Glint.exe --claude-hooks install`, `remove` or `status` | Manages the Claude mascot's hooks. |

## Credits

Exchange rates by [ExchangeRate-API](https://www.exchangerate-api.com).

## License

[MIT](LICENSE) © 2026 The Glint Authors
