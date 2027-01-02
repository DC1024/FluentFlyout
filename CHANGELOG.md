# Changelog

All notable changes to **FluentFlyout Lyrics** are recorded here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/). This fork began with FluentFlyout **2.16.1**.
The [upstream sync log](docs/lyrics-integration/upstream-sync.md) records later imports.

## [Unreleased]

### Added

- Persian localization with right-to-left layout and updates to six other languages
- A note about word timing when the NetEase lyrics source is enabled
- Taskbar playback progress along the widget edge or around the cover, including vertical taskbars
- Independent lock-key flyout placement and an option to disable keyboard-hook activation for volume and media keys
- QQ Music V2, individual lyric channel switches and configurable match scores
- Manual lyric search with editable metadata, a one-time selection, a saved choice and a per-song reset

### Fixed

- Match the active player by its app ID, registered path or complete executable name. Recheck
  the target after a restart and skip player volume changes when the match is ambiguous
- Let both media layouts close after the last player exits. Clear old artwork, controls and
  player details while the always-visible flyout is empty
- Send feedback and repository links to DC1024/FluentFlyout and list both upstream projects
  separately on the About page
- Keep simultaneous launches from registering multiple instances with Windows. A second
  manual launch opens settings in the existing instance while logon launches stay silent
- Retry audio session discovery after a temporary device failure and ignore late volume
  changes from an expired player. Continue cleanup if a disconnected session fails to close
- Complete the Persian lyrics and status messages. Switch reading direction and remeasure
  taskbar text when the language changes. Keep other preferences when a saved language is unavailable
- Read current system or player volume before applying a wheel step. Recognize dedicated headset
  Play and Pause commands and clear hover feedback when the visualizer becomes inactive
- Retry visualizer capture when an output is slow to appear or stops unexpectedly. Limit retries
  while the device produces no audio buffers
- Wait for media and window initialization before updating portable autostart. Keep the startup
  switch in sync with Windows and honor minimized launches
- Follow the latest default audio output, release disconnected sessions and prevent volume
  polling from changing mute state. Filter duplicate keyboard, headset and shell notifications
- Cancel pending lyric saves and resets when playback changes. Distinguish disabled or
  unreachable sources from searches with no matches
- Treat imported V1 song bindings as manual choices so resetting a song keeps automatic matches
- Exclude the x64-only Mica helper from ARM64 builds and check native SQLite and theme resources
  in extracted Windows packages
- Stop closed settings windows from responding to theme and language changes or finishing delayed navigation
- Fail the offline lyrics probe when a required adapter or dependency is missing, and honor the ARM64
  option when running verification manually
- Refresh the tray bounds when Explorer replaces the notification area. Keep the widget and
  spectrum within a free span that avoids Start, search, app buttons and the tray
- Point portable users to Actions builds and this changelog. Show a separate message when no
  release notes are available so opening settings again does not repeat a network error

- Cancel obsolete manual searches when playback changes, including a search closed during metadata mapping.
  Keep the original track when editing search text or receiving late duration updates
- Keep the last valid taskbar element bounds visible while a new UI Automation request is pending
- Preserve saved lyric selections when the player reports or corrects the track duration late
- Load the settings search generator on an x64 host when publishing for ARM64

- Taskbar XAML lookups no longer block the UI thread. The calls already ran on the thread pool, but
  the dispatcher thread then sat in `Wait(1000)` / `Wait(500)` for up to three elements per pass — 4.5
  seconds of stall against a 1.5-second timer, measured in the wild as four query timeouts followed by
  4.4 seconds without audio callbacks. Because the widget window is a cross-process child of the
  taskbar, a blocked UI thread also stalls Explorer's synchronous messages and its own UIA walk into
  that subtree, which is how a slow lookup turned into an unclickable taskbar. Probes now start
  without waiting, are harvested when they finish, and a probe that finds a *changed* rectangle wakes
  the layout up instead of the caller waiting for it
- The widget no longer stays invisible for the rest of the session when Explorer takes longer than a
  minute to come back. The "Explorer is restarting" gate used to be a boolean that only the success
  path cleared, so a single timeout — or a single exception — froze taskbar integration until the app
  was restarted; it is now a deadline that expires on its own, and recovery releases it on every path

### Changed

- Check for taskbar changes every 500 ms while keeping full idle layout passes 1.5 seconds apart
- Synced FluentFlyout through `380e37f` and adapted TaskbarLyrics through `d87a08d`
- Merged FluentFlyout through `7beb62b`, including cover backgrounds, pixel alignment, input handling and display recovery
- Ported TaskbarLyrics Core improvements through `089ae45`. Final results now use a bounded in-memory cache and a dedicated SQLite database. Legacy JSON results are imported without modifying the original files

- Install instructions point at the release page now. The old advice — dig a zip out of the Actions
  artifacts — still works for unreleased `master` builds, but those need a GitHub login and expire
  after thirty days, which is a poor first experience for a release
- Startup is diagnosable from the log now: every widget gets one line when it attaches to a taskbar
  (which handle, whether it fell back to the main bar) and one when it first manages to position
  itself, plus a throttled warning when positioning is skipped because the taskbar handle is not
  ready yet — that branch used to return silently, which is why "sometimes it doesn't come up after
  boot" left nothing behind to look at. Ten log files are kept instead of three

## [1.0.0] — 2026-11-01

First release. 27 pull requests, 2026-10-27 → 2026-11-01.

### Added

**Taskbar lyrics** — lyrics replace the title and artist inside the taskbar widget while a track plays.

- Word-by-word highlighting, with a three-level scan fallback for sources that only carry line timing
- Translation line under the current lyric
- QQ Music, Kugou, NetEase Cloud Music and LRCLIB as sources
- Per-track offset in milliseconds, saved per song
- Custom colour (`#RRGGBB` / `#AARRGGBB` / `#RGB`) and alignment
- Eight lyrics settings on a dedicated page
- Four taskbar orientations measured and laid out separately; the left taskbar is mirrored rather
  than rotated, and the vertical layout runs one glyph per row down the main axis
- A line too long for a vertical taskbar scrolls along the main axis instead of being cut off
- Instrumental tracks lay out a proper placeholder instead of repeating the last frame

**Junk metadata is kept out of the capsule** — Chinese sources ship the opening title card
(`song - artist`, up to thirty seconds of screen time) and the full credit roll as *timed lyric
lines*. Both are now recognised and dropped before layout, so the capsule is sized by real lyrics
rather than by whichever recording-credits line happens to be the longest.

### Changed

- Renamed to **FluentFlyout Lyrics** (`FluentFlyoutLyrics.exe`, `FluentFlyoutLyrics` assembly).
  Settings folder, single-instance mutex, window events and autostart value names were deliberately
  left alone, so an upgrade from upstream keeps settings and lyric cache intact
- Autostart now starts silently in the tray instead of opening the settings window on every boot
- Synced upstream commits up to 2.16.1, including the taskbar widget's first-frame flash fix
- README rewritten for the fork, in English and Chinese, with screenshots and a settings table

### Fixed

- **Vertical taskbars showed no lyrics at all** — the panel width was never written, so a `Canvas`
  inside a `Width="Auto"` stack panel measured to zero and nothing was laid out. No error either
- **Long vertical lines were cut off at the sixth character** — the panel now measures its wrapped
  length and grows along the main axis
- **The left taskbar rendered unmirrored** — the block was rotated where it should have been mirrored
- **Vertical lines triggered a full-window relayout on every wrap** — the panel now reports its main
  axis length instead
- **NetEase Cloud Music and Kugou never advanced the lyrics** — those players leave the Windows media
  timeline at zero; the pipeline falls back to a local monotonic clock, guarded by a track-length
  sanity check so a bogus estimate cannot make the position wrap early
- **Repeat-one left the clock stuck at the end of the track** — it now resets on wrap
- **The capsule resized on every line** — width is measured once per track instead of per line
- **Opening the lyrics settings page crashed the app** — one icon name in the alignment card was not a
  real enum value, which only throws when the page is constructed
- **The lyrics database never created its table**, so every track logged `no such table` before
  falling back
- **Unplugging a monitor moved the widget to another screen** — the target display is identified by
  device path now, not by index
- **Instrumental frames re-applied stale content** — frame application is idempotent again

### Engineering

- Test project built from scratch: **900 cases** across 550 `[Fact]` and 88 `[Theory]` methods. The
  lyrics engine avoids `System.Windows`, so retrieval, parsing, timing and layout maths are testable
  without a UI thread
- A 72-screenshot visual acceptance matrix: four orientations × light/dark × several DPI scales
- A CI gate that rejects icon names which are not real enum values — the class of bug that crashed
  the settings page
- A portable build workflow, so a testable binary is one download away
- Architecture notes and a performance baseline under `docs/lyrics-integration/`
