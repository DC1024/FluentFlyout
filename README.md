<h1 align="center">FluentFlyout Lyrics</h1>

<p align="center">
  <strong>Synchronized lyrics in the Windows taskbar — on top of everything FluentFlyout already does.</strong>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-GPL--3.0-blue"></a>
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-lightgrey">
  <img alt="Upstream" src="https://img.shields.io/badge/upstream-FluentFlyout%202.18.1-informational">
  <img alt="Tests" src="https://github.com/DC1024/FluentFlyout/actions/workflows/verify.yml/badge.svg?branch=master">
</p>

<p align="center">
  <strong>English</strong> | <a href="README.zh.md">简体中文</a> | <a href="README.vi.md">Tiếng Việt</a>
</p>

---

FluentFlyout Lyrics is a fork of [FluentFlyout](https://github.com/unchihugo/FluentFlyout) — the Fluent 2 media flyout for Windows with an audio flyout, a lock-key flyout and a taskbar widget.

This fork keeps **every feature of the original** and adds a lyrics engine that draws synchronized lyrics inside the taskbar widget: word-by-word highlighting, a translation line, and first-class support for vertical taskbars. It also fixes a set of everyday problems and puts the lyrics pipeline under automated test.

It is an enhancement, not a rewrite — upstream changes are merged monthly.

## What's different 🆚

| | FluentFlyout (upstream) | FluentFlyout Lyrics |
|---|---|---|
| Audio / lock-key / up-next flyouts | ✅ | ✅ |
| Taskbar widget | ✅ | ✅ |
| **Taskbar lyrics** | ❌ | ✅ word-by-word · translation line · vertical taskbars · per-track offset |
| Lyrics sources | — | QQ Music · QQ Music V2 · Kugou · NetEase Cloud Music · LRCLIB |
| Autostart behaviour | opens the settings window | starts silently in the tray |
| Lyrics pipeline tests | — | [900+ automated cases](https://github.com/DC1024/FluentFlyout/actions/workflows/verify.yml) |

### 1. Taskbar lyrics 🎤

The largest addition. Lyrics replace the title and artist inside the taskbar widget while a track is playing.

<p align="center">
  <picture>
    <source width="600" media="(prefers-color-scheme: dark)" srcset="docs/images/lyrics-horizontal-dark.png" />
    <source width="600" media="(prefers-color-scheme: light)" srcset="docs/images/lyrics-horizontal-light.png" />
    <img width="600" src="docs/images/lyrics-horizontal-light.png" alt="Current lyric line with its translation underneath">
  </picture>
</p>
<p align="center">
  <picture>
    <source width="120" media="(prefers-color-scheme: dark)" srcset="docs/images/lyrics-vertical-dark.png" />
    <source width="120" media="(prefers-color-scheme: light)" srcset="docs/images/lyrics-vertical-light.png" />
    <img width="120" src="docs/images/lyrics-vertical-light.png" alt="The same lyrics on a vertical taskbar, one glyph per row">
  </picture>
</p>
<p align="center">
  <sub>Rendered at 200% scale — horizontal taskbar above, vertical below. The widget draws the lyrics; the taskbar background is drawn by the screenshot probe.</sub>
</p>

- **Word-by-word highlighting** — karaoke-style fill for sources that carry per-syllable timing, with a three-level scan fallback when the timed source only gives line-level data
- **Translation line** — the second line shows the translation when the source has one, otherwise the next line
- **Vertical taskbars** — lyrics run one glyph per row down the taskbar, and a line too long for the screen scrolls along the main axis instead of being cut off
- **Four taskbar orientations** — top, bottom, left and right are all measured and laid out separately; the left taskbar gets a mirrored layout rather than a rotated one
- **Per-track offset** — nudge lyrics earlier or later in milliseconds; saved per track
- **Custom colour and alignment** — follow the system theme, or set your own `#RRGGBB` / `#AARRGGBB` / `#RGB`
- **Runs alongside the visualizer** — both can be enabled at once and share the available width
- **Credit blocks kept out of the capsule** — Chinese sources ship the opening title card and the full credit roll as *timed lyric lines*, which used to play for thirty seconds and stretch the whole song's width to the taskbar ceiling. Both are now dropped before layout, so the capsule is sized by real lyrics

### 2. Silent autostart

With startup enabled, the portable app updates its Windows logon entry after media and window initialization succeeds. The entry uses `--minimized` so a second sign-in launch exits quietly. A manual launch still opens settings in the existing instance.

The MSIX version uses the Windows startup task. If Windows has disabled it, check **Settings → Apps → Startup**.

### 3. Bugs fixed

- **Vertical taskbars showed no lyrics at all.** The panel width was never written by the host; a `Canvas` inside a `Width="Auto"` stack panel measures to zero, so nothing was ever laid out — and nothing errored either.
- **Long vertical lines were cut off mid-word.** The panel now measures the wrapped height with a real `TextBlock` and grows along the main axis to fit.
- **The lyrics database never created its table**, so every track logged `no such table` before falling back.
- **NetEase Cloud Music and Kugou never advanced the lyrics.** Those players leave the Windows media timeline at zero; the fork now falls back to a local monotonic clock, guarded by a track-length sanity check (≥ 30 s) so a bogus estimate can't make the position wrap early.
- **Repeat-one left the local clock stuck at the end of the track.** It now resets on wrap.
- **Opening the lyrics settings page crashed the app.** One icon name in the alignment card was not a real enum value; it only threw at runtime, when the page was constructed.
- **The lyrics panel resized on every line.** Width is now measured once per track from the widest line, so the capsule stops breathing as lines change.
- **Unplugging a monitor moved the widget to another screen.** The target display is now identified by device path instead of index.
- **Instrumental frames re-applied stale content.** Frame application is now idempotent.

### 4. Performance guards

- The frame pump runs at 33 ms and stops entirely when lyrics are off — no idle cross-process COM calls
- Word-by-word scanning drops to cheaper strategies when the timed data doesn't need the expensive one
- A budget counter caps full-window relayouts, so a long line can't trigger a re-layout on every frame
- Lyrics and the visualizer can share the taskbar instead of one silently disabling the other

### 5. Engineering

- **Over 900 automated tests.** The lyrics engine is kept free of `System.Windows`, so retrieval, parsing, timing and layout maths are all testable without a UI thread
- A **72-screenshot visual acceptance matrix** covering four taskbar orientations × light/dark × multiple DPI scales
- A CI gate that rejects icon names which aren't real enum values — the class of bug that crashed the settings page
- A portable build workflow, so a testable binary is one download away
- [Architecture notes](docs/lyrics-integration/architecture.md) documenting the layer boundaries and the non-obvious timing rules

## Install 📥

This fork provides portable test builds. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) before launching the app. See [CHANGELOG.md](CHANGELOG.md) for changes.

### 1. Download from GitHub Actions

1. Sign in to GitHub and open the [portable build workflow](https://github.com/DC1024/FluentFlyout/actions/workflows/build-portable.yml). Choose the most recent successful run on `master` and check that its commit includes the changes you need.
2. Under **Artifacts** at the bottom of the run page, download `FluentFlyoutLyrics-portable-win-x64`.
3. Extract the download. If it contains `FluentFlyoutLyrics-portable-win-x64.zip`, extract that file too. Keep the folder intact and run `FluentFlyoutLyrics.exe`.

On ARM64, choose a successful manual run that includes `FluentFlyoutLyrics-portable-win-arm64` and install the ARM64 desktop runtime. The ARM64 package uses MicaWPF's built-in Windows color fallback.

Artifacts expire after 30 days. Automatic builds on `master` require a change to the lyrics core, the WPF app or the portable workflow. Maintainers can also start a build manually. If no suitable artifact is available or you need the latest commit, build from source.

### 2. Build it yourself

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Git, then run the following commands in PowerShell. The `GitHub Release` configuration builds the portable app locally.

```powershell
git clone https://github.com/DC1024/FluentFlyout.git
cd FluentFlyout
dotnet publish FluentFlyoutWPF/FluentFlyout.csproj -c "GitHub Release" -r win-x64 --self-contained false -o ./portable
.\portable\FluentFlyoutLyrics.exe
```

### Moving from upstream

Settings stay in `%APPDATA%\FluentFlyout`. The app keeps the existing single-instance mutex and imports older lyric results automatically.

The executable name did change though, so hand over once:

1. Quit the original from its tray menu
2. Delete the old `FluentFlyout.exe` (or the whole old folder)
3. Run `FluentFlyoutLyrics.exe` once — it rewrites the autostart entry to point at itself

Don't run both at once: they share the mutex, so the second one simply exits.

Upgrading **between builds of this fork** needs none of that. Settings, the lyric cache and the single-instance identity all live outside the install folder, so replacing the folder is the entire procedure.

## Settings

All lyrics options are on the **Lyrics** page. The taskbar widget has to be on first.

| Setting | What it does |
|---|---|
| Show lyrics on the taskbar | The switch itself. Needs the taskbar widget |
| Lyrics font size | In pixels. Shrinks automatically when the taskbar is too short |
| Show translation line | Second line shows the translation when available, otherwise the next line |
| Word-by-word highlight | Light up the current line as it is sung. Off saves CPU |
| Force single line | Current line only — no translation, no next line |
| Lyrics color | Empty follows the system theme. Accepts `#RRGGBB`, `#AARRGGBB` or `#RGB` |
| Text alignment | Horizontal position of short lines. Lines that need scrolling always start from the left |
| Offset for current track | Positive makes lyrics earlier, negative later, in milliseconds. Saved per track |
| Lyric sources and matching | Enable individual channels and adjust the minimum and preferred scores. Defaults are 80 and 95 |
| Choose lyrics for the current track | Load the current track, edit the title, artist or album, search and apply a result. Optionally remember the selection for that title and artist or restore automatic matching |

Automatic matching searches enabled channels in parallel. Priority runs from QQ Music through QQ Music V2, Kugou and NetEase Cloud Music to LRCLIB. Changes apply to the next lookup. The first enabled channel can win immediately at the preferred score.

Final results and saved choices live in `%APPDATA%\FluentFlyout\Lyrics\lyrics-cache-v2.db`. The first use imports compatible JSON results from `%APPDATA%\TaskbarLyrics\database` and keeps the original files.

Choices imported from `user-lyric-bindings-v1.json` apply across source configurations. **Forget choice and match automatically** clears the saved choice for that title and artist. Other songs and automatic matches stay cached. On upgrade, an older unscoped entry is moved only when the original V1 file still matches its metadata and lyric content.

Under **Taskbar Widget**, choose an edge progress bar, a cover progress ring or no progress indicator. **Lock Keys** has its own flyout position. In **Advanced**, you can disable the keyboard hook if media or volume shortcuts conflict with another app.

The mouse wheel can adjust system volume or the active player. In player mode, scrolling leaves system volume unchanged if the player's audio session is unavailable.

Persian, Arabic and Hebrew use a right-to-left layout. Missing translations fall back to English. If an imported language is no longer supported, the app follows the system language and keeps the rest of your preferences.

## Relationship with upstream

- The original app comes from [unchihugo/FluentFlyout](https://github.com/unchihugo/FluentFlyout).
- The lyrics engine incorporates selected Core changes and tests from [ANYNC/TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics). The [sync log](docs/lyrics-integration/upstream-sync.md) records the exact commits.
- Upstream changes are merged **monthly**, as merge commits rather than squashes so the ancestry stays intact and the next merge doesn't replay the same diff.
- This fork's own work sits on top; conflicts are resolved by hand rather than silently dropped.

## Known differences

- Only the **English and Simplified Chinese** dictionaries carry the new product name. Dutch and Turkish use possessive suffixes (`FluentFlyout's`, `FluentFlyout'un`) that a blind rename would turn into broken grammar, and the remaining 27 languages are maintained upstream on Weblate — renaming them here would only create merge conflicts. This is a trade-off, not an oversight.
- The root namespace is still `FluentFlyoutWPF`. It is an internal identifier; renaming it would touch 127 files with zero user-visible benefit.
- The MSIX packaging path is defined but not exercised: there is no Store signing certificate in this repository.

## Credits 🙌

- [Hugo Li](https://unchihugo.github.io) — original developer of FluentFlyout, Microsoft Store publisher, CN & NL translations
- [ANYNC](https://github.com/ANYNC/TaskbarLyrics) — TaskbarLyrics, whose Core layer the lyrics engine was ported from
- [LiAuTraver](https://github.com/LiAuTraver), [AksharDP](https://github.com/AksharDP), [nopeless](https://github.com/nopeless) — upstream code contributors
- [Hykerisme](https://github.com/Hykerisme) — upstream CN translation

## License

GPL-3.0-or-later, inherited from FluentFlyout — see [LICENSE](LICENSE). The TaskbarLyrics-derived core keeps its MIT notice in [LICENSE-TaskbarLyrics](LICENSE-TaskbarLyrics). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

### Dependencies

- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)
- [Dubya.WindowsMediaController](https://github.com/DubyaDude/WindowsMediaController)
- [MicaWPF](https://github.com/Simnico99/MicaWPF)
- [Microsoft.Toolkit.Uwp.Notifications](https://github.com/CommunityToolkit/WindowsCommunityToolkit)
- [NAudio](https://github.com/naudio/NAudio)
- [NLog](https://nlog-project.org/)
- [unchihugo.WPF-UI](https://github.com/unchihugo/wpfui)
- [WPF-UI-Tray](https://github.com/lepoco/wpfui)
