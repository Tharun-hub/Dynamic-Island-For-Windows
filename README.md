# WinIsland

A lightweight WPF media island for Windows, using Windows system media controls.

## Build in Visual Studio 2022

Install the **.NET desktop development** workload and .NET 8 SDK, then open
`WinIsland.csproj`. Choose **Release**, build with **Ctrl+Shift+B**, and launch
with **Ctrl+F5**. Quit any existing WinIsland instance first using its right-click
menu. The island appears when playback starts and hides after 20 seconds paused
when collapsed.

## Spotify and Apple Music

Both Spotify desktop/Store sessions and Apple Music are recognized. Playing
sessions take priority over paused ones, so playing Spotify replaces paused Apple
Music (and vice versa). When both music apps play, Windows' current media session
breaks the tie. Other Windows media players remain available as fallbacks.

WinIsland observes playback changes from all open sessions; it does not poll for
players or require a Spotify account connection/API key. Artwork, title, playback
buttons, and seeking use the selected player's Windows media session. Seeking is
available only when the player advertises support for the current track. The
installed Apple Music version tested here does not advertise position control.

## App volume slider (first feature for review)

The expanded island has a separate volume slider below the seek bar. It adjusts
the selected player's Windows audio-session volume, like the app control in
Windows Volume Mixer. It never adjusts system/output-device volume or sends
volume media keys. This level can be separate from a player's own internal volume
setting. Existing app mute is preserved and shown as `Muted`.

Click or drag anywhere on the slider; dragging continues outside the island until
release. The island stays open during the drag. Spotify desktop, Spotify Store,
and Apple Music are mapped by explicit process name or exact packaged-app identity.
Unmapped players (including browser tabs), missing audio sessions, and disconnected
devices show an unavailable slider rather than changing a different volume.
If unavailable, start playback so the player creates its audio session.

Audio operations run on a worker thread. Drag writes are combined, and external
Volume Mixer changes are read every two seconds only while the island is expanded.
All active output devices are checked so a player routed to headphones can still
be controlled. Switching players cancels queued adjustments from the old player.
No extra runtime packages were added.

Review this slider before starting the next feature. Approved backlog, in order:
manual player selection, artwork accent colors, fullscreen hiding, timer/Pomodoro,
battery/charging alerts, microphone mute indication/control, and a system tray menu.
Position controls and pin-expanded mode are excluded.

## Collapse animation fix

The transparent native window remains 400 by 160 DIPs. The visible pill alone
animates down to 190 by 34 DIPs. Previously, resizing and recentering the native
window after the clip animation finished could cause a brief width jump.

Pixels outside the visible pill remain fully transparent. Windows passes mouse
input through zero-alpha portions of layered windows, so this does not add an
invisible clickable rectangle around the compact pill.
See [Microsoft's layered-window documentation](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features#layered-windows).

## Verification

```powershell
dotnet run --project tests/WinIsland.Tests.csproj -c Release
```

The suite checks player-selection scenarios, native window bounds and visible
geometry during collapse, rendered transparency, animation reversal, timeline
math, and seeking through a private muted Windows media player. It briefly opens
test windows; it does not seek or change playback in the user's music apps.
Volume tests use a separate silent PCM stream, restore its volume afterward, and
compare all output-device volumes and other apps' session volumes before and after.
UI tests cover queued/stale requests, player switching, unavailable audio, and
produce `artifacts/volume-slider-preview.png` for visual review.

The app-volume update passed 76 checks, including UI behavior and real Core Audio
isolation checks. Neither Apple Music nor Spotify was exposing a live media
session during the final check, so please review the slider with your player.
No sub-10-MB memory guarantee is made for this WPF build.

To publish a single executable using the installed .NET runtime:

```powershell
dotnet publish WinIsland.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o out/updated
```

`out/updated/WinIsland.exe` is the updated build. `out/WinIsland.exe` is the original
preserved executable and does not contain these changes.
