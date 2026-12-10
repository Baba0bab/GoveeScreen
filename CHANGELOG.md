# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [2.5.0-beta.2] - 2026-12-10

### Added
- Displays plugged in or unplugged while GoveeScreen runs are picked up on their own: the home page, the *Display* page and the tray menu update without *Refresh*. A new display is listed but not captured until you choose it.
- Displays turned off with their power button are detected too, including those that Windows keeps on the desktop once off: GoveeScreen asks them whether they are on over DDC/CI (*Detect displays turned off* in Settings, on by default; turn it off if a display misbehaves). A display turned off among several chosen ones no longer counts in the color.
- A *When all the chosen displays are off* setting (Settings, *Lamp power*) picks what the lamp does when all the chosen displays are off or unplugged: turn off (default), follow the other displays still on, show the fixed color, or stay as it is. If only some of the chosen displays are off, the lamp follows those still on.

### Changed
- A chosen display that is unplugged (or turned off, for displays that disappear from Windows when off) leaves the capture but stays chosen, and is captured again as soon as it is back. When none of the chosen displays is left, the lamp turns off until one of them comes back (or does what *When all the chosen displays are off* asks), and the home page shows *Display off*; choosing another display turns the lamp back on. Before, GoveeScreen kept retrying the capture and the lamp stayed on its last color. With no display at all, the lamp also turns off until one is connected.
- Displays are recognized by their model and serial number (without a serial number, by the port they use), so the chosen displays, their weights and the full-screen display order stay with the right display when Windows renumbers it (another port, a dock, a new graphics driver). Existing settings carry over, and older versions still read the chosen displays.

## [2.5.0-beta.1] - 2026-12-09

### Added
- A new *Rendering* page (`Ctrl+4`; *Settings* moves to `Ctrl+5`) gathers how the screen's colors become the lamp's. Every setting applies to the lamp right away, even on a still image, and *Reset* brings back the original rendering. Its defaults give exactly the rendering of earlier versions.
  - *Brightness*: the intensity is now a slider from 10 % to 400 % (also on the home page), with a *minimum* and a *maximum brightness* for the lamp. *Fixed brightness* replaces *Max*: the lamp stays at the maximum brightness and only the color follows the screen.
  - *Color*: *Lamp color* (average or dominant) moves here from the *Display* page, with a *sensitivity* for the dominant color (how small or pale a colored area may be to win over the average). Color correction for the screen's colors: *Saturation* (0 to 200 %), *Gamma* (0.5 to 3), *Full color* (colors pushed to full strength, all the way or only part of it, so that only the brightness shows how dark the image is; black, greys and white stay as they are) and *White balance* (red, green and blue gains, to correct the tint of the lamp). The fixed color is never corrected.
  - *Transitions*: *Smooth transitions* moves here from the *Display* page, with the *transition duration* (0.05 to 2 s, 0.23 s by default), and a *send threshold*: the smallest change sent to the lamp.
- *Display → Capture* gets settings for what is analyzed. They apply right away, even on a still image, and their defaults give the analysis of earlier versions.
  - *Analysis precision*: size of the reduced image that is analyzed, *Low*, *Normal* (as before, about 120 px wide), *High* or *Very high* (about 480 px wide, 16 times more pixels). Higher finds black bars and small colored areas more accurately, at a higher GPU/CPU cost; the average color does not change, the reduced image is already an exact average of the screen.
  - *Black bars*: *Off*, *Top and bottom* (as before) or *All sides*, which also leaves out the bars on the left and right (a 4:3 picture on a wide screen). The *black level*, the share of black pixels for a *black line* and the *maximum bar size* can be set.
  - *Screen weights*: with several displays selected, how much each one counts in the color, from 10 % to 100 % (all at 100 % by default, as before). Applies to the average and the dominant color.
- *Settings → Lamp power* chooses what GoveeScreen does with the lamp. The defaults keep the earlier behavior.
  - *When GoveeScreen starts*: turn the lamp on, only if it is already on (otherwise GoveeScreen starts paused and leaves it off), or start paused without touching it.
  - *When paused*: turn the lamp off, or keep the current color. With *Pause on lock*, locking Windows still turns it off. The *Pause* button's tooltip says which one applies.
  - *When GoveeScreen closes*: turn the lamp off, leave it as it is, or restore its previous state (on or off, color or white, brightness), read from the lamp at startup before GoveeScreen controls it (a scene from the Govee app is not restored). A lamp that GoveeScreen never controlled (still paused since it started) is left alone.
- *Display → Fixed color*: save your own colors with *+* after the ready-made ones (up to 20); right-click one to remove it.
- *Settings → Inactivity → Turn the fixed color off when idle*, with its own delay: the fixed color no longer follows the still-screen setting. Existing settings carry over (same on/off and delay as the still-screen setting).

### Changed
- Tray menu → *Intensity*: 50 %, 100 % and 200 % set the intensity slider, *Max* turns fixed brightness on; no entry is ticked for another intensity.
- Existing settings carry over: an intensity of 50 %, 100 % or 200 % becomes the same slider value, *Max* becomes fixed brightness. The former `BrightnessLevel` setting is still written (closest level) for older versions.
- *Home → Capture* only shows the capture rate: smoothing is now on the *Rendering* page.
- Changing the analysis precision restarts the capture sessions, with a very short gap.

## [2.4.0] - 2026-12-05

### Added
- *Display → Lamp source → Fixed color*: an entry next to the displays that gives the lamp a color of your choice instead of the screen, or keeps it off. Choose a ready-made color, your own (hue and saturation sliders, or a `#RRGGBB` code) or a white from warm to cool (the lamp's white LEDs, 2200 to 6500 K), with its own brightness. The fixed color replaces the displays: ticking it unticks them, ticking a display goes back to the screen, and unticking the last display selects it. It can also be picked from the home page and the tray menu (*Display*), and its settings can be changed before it is selected.
- With *Follow only the full-screen app* on, the fixed color makes the lamp light up only for full-screen apps: choose *Off* and the lamp stays off until a game or a video goes full screen on any display, then fades back to the fixed color (or turns off) about 3 s after it leaves full screen.
- *Settings → Idle screen*: with the fixed color, the lamp turns off when the keyboard and mouse have not been used for the chosen delay.

### Changed
- With a single display, *Home → Display* (to pick the fixed color) and *Display → Full screen* are now shown too.
- Nothing is captured while the fixed color is shown.

## [2.3.0] - 2026-11-30

### Added
- *Display → Source displays*: choose several displays. The lamp takes the color of all of them together, each display counting as much as the others whatever its resolution (black bars are still detected display by display). Several displays can also be ticked from the home page and the tray menu; at least one stays selected.
- *Display → Full screen → Follow only the full-screen app*: when an app is in full screen (game, video), the lamp follows only its display, then returns to the chosen displays when it leaves full screen. Off by default. Its options:
  - *Displays watched*: only the chosen displays, or all of them (a full-screen app on a display that is not chosen counts too).
  - *Several apps in full screen*: follow the app used last (default), the app type (*Game*, *Video*, *Other*, in an order you choose), or a fixed display order. Games are recognized through the Windows Game Bar and the game store folders (Steam, Epic, GOG, Xbox, Ubisoft, EA…), videos are web browsers and video players; the type of an app that is detected wrongly can be set by hand.
- The home page shows the full-screen app the lamp is following.

### Changed
- Full-screen apps are detected on every display, not only for the window in the foreground: a video left in full screen on a second display while you work on another one is seen.
- Displays captured together share one Direct3D device per graphics card: three displays use about as much memory as one.
- *Home → Display*: the display buttons can be combined; beyond four monitors, a button opens the *Display* page instead of the drop-down.

### Fixed
- When the picture stops changing right after a change (a slide, a paused video, a window that just opened), the lamp now takes the final image: it used to keep the one before it, and smoothing could stop halfway to the new color.

## [2.2.0] - 2026-11-30

### Added
- *Display → Capture → Lamp color*: choose between *Average* (the mean color of the screen, as before) and *Dominant*, the most present vivid hue. Dominant keeps a red neon red in a dark scene or a blue sky blue above grey buildings, where the average turns dull; a mostly grey or white image (a document, the desktop) still gives its average color. Brightness follows the whole image in both modes. *Average* stays the default.
- *Home → Display*: when several monitors are connected, switch the captured display in one click from the home page (a drop-down beyond four monitors).

## [2.2.0-beta.1] - 2026-11-21

### Added
- *Display → Capture → Lamp color*: choose between *Average* (the mean color of the screen, as before) and *Dominant*, the most present vivid hue. Dominant keeps a red neon red in a dark scene or a blue sky blue above grey buildings, where the average turns dull; a mostly grey or white image (a document, the desktop) still gives its average color. Brightness follows the whole image in both modes. *Average* stays the default.
- *Home → Display*: when several monitors are connected, switch the captured display in one click from the home page (a drop-down beyond four monitors).

## [2.1.0] - 2026-11-21

### Added
- *Settings → Idle screen → Turn off when the screen is still*: the lamp turns off when the picture has not changed and the keyboard and mouse have not been used for a chosen delay (1 to 60 minutes, 10 by default), for example a paused video or a computer left on. It turns back on as soon as the picture changes or at the first input. Off by default.
- The interface is now available in English, French, German and Spanish. It follows the Windows display language by default (English when Windows uses another language); pick a language in *Settings → General → Language*, then restart the app from the button that appears.

## [2.0.0] - 2026-11-21

First public release of GoveeScreen 2, a complete rewrite in C# / .NET 10 + WPF of the original Python app (kept on the `v1-python` branch).

### Added
- GPU screen capture (Windows.Graphics.Capture + Direct3D 11) with a pixel shader that reduces each frame to a ~160×90 thumbnail before it reaches the CPU; compatible with full-screen games and videos.
- Almost no CPU on a still screen: a frame is only processed when the image changes, and capture is released while paused.
- Frame rate *Auto* (up to 30 FPS) or 10 / 15 / 30 / 60 FPS, accurately paced on high refresh rate displays.
- Automatic switch to window capture when an exclusive full-screen game leaves the display black, and back.
- Letterbox detection, taskbar excluded outside full screen, optional color smoothing.
- Govee lamp discovery on the local network and connection test.
- Choice of the captured monitor, shown with its model name.
- Intensity multiplier: 50 %, 100 %, 200 % or Max.
- Optional pause when the Windows session is locked, with the lamp turned back on as soon as the lock screen lights up.
- Notification area icon with quick actions (pause, intensity, display); the window is destroyed while hidden to save memory.
- Start with Windows, optionally hidden.
- Windows installer (per user, no administrator rights, Start menu and desktop shortcuts, clean uninstall) and portable version.
- Automatic updates from GitHub Releases: checked at startup and every 12 hours, downloaded in the background (delta packages), installed when the app closes or right away with *Redémarrer et mettre à jour* (settings, side menu or tray menu). Automatic checks, automatic installation and pre-releases can be turned on or off in *Paramètres → Mises à jour*.
- Settings of the Python version (`~/govee_config.json`) imported on the first launch.

[Unreleased]: https://github.com/Baba0bab/GoveeScreen/compare/v2.5.0-beta.2...HEAD
[2.5.0-beta.2]: https://github.com/Baba0bab/GoveeScreen/compare/v2.5.0-beta.1...v2.5.0-beta.2
[2.5.0-beta.1]: https://github.com/Baba0bab/GoveeScreen/compare/v2.4.0...v2.5.0-beta.1
[2.4.0]: https://github.com/Baba0bab/GoveeScreen/compare/v2.3.0...v2.4.0
[2.3.0]: https://github.com/Baba0bab/GoveeScreen/compare/v2.2.0...v2.3.0
[2.2.0]: https://github.com/Baba0bab/GoveeScreen/compare/v2.1.0...v2.2.0
[2.2.0-beta.1]: https://github.com/Baba0bab/GoveeScreen/compare/v2.1.0...v2.2.0-beta.1
[2.1.0]: https://github.com/Baba0bab/GoveeScreen/compare/v2.0.0...v2.1.0
[2.0.0]: https://github.com/Baba0bab/GoveeScreen/releases/tag/v2.0.0
