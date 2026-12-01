# SnapForge

A Windows screen-capture and annotation tool in the spirit of Snagit. Native WPF on .NET 10.

## Run

Requires Windows 10 (2004) or later and the .NET 10 SDK. From the `SnapForge` folder:

```powershell
cd SnapForge
dotnet run -c Release
```

Or build once and launch `SnapForge\bin\Release\net10.0-windows10.0.19041.0\SnapForge.exe`. Add `--tray` to start hidden in the tray.

## Features (v0.1)

**Capture**
- **All-in-One**: press **Print Screen**. The screen freezes and the UI element under the cursor is highlighted. Click to take it, or drag to select a region. Then choose Image, Video or Scrolling.
  - **Smart selection:** highlights panels, toolbars, lists and buttons inside windows (UI Automation). Hover over a title bar for the whole window; the mouse wheel steps to a larger or smaller element.
  - A magnifier shows the exact pixel position and colour. Enter = full screen, Esc / right-click = cancel.
- **Full screen** of all monitors: **Ctrl+Shift+Print Screen**
- **Scrolling capture**: **Ctrl+Alt+Print Screen**, the "Scrolling" mode in the capture window, or the tray menu. Click a window or drag over the area that scrolls. SnapForge scrolls it with the mouse wheel and stitches the frames into one long image. It starts from the current scroll position and stops at the end, at 20,000 px, or when you press **Esc** or **Stop**.
  - Sticky headers and footers (title bars, toolbars, status bars) appear only once
  - The scrollbar is cropped out automatically
  - The progress panel never appears in the capture
- **Repeat last capture**: **Ctrl+Shift+Alt+Print Screen** (or Capture menu / tray) captures the same area again, image, scrolling or video, without the selection overlay. If the area is no longer on screen, you choose a new one.
- Delay timer (3/5/10 s), optional mouse cursor, auto-copy to clipboard
- Tray icon plus a compact capture window. Per-monitor DPI aware, works across monitors.

**Video recording**
- **Shift+Print Screen** (press it again to stop), **⏺ Record** in the capture window or editor, or the tray menu.
- Click a window, drag a region, or press Enter for the full screen. A 3-2-1 countdown starts it.
- Records H.264 MP4 at 30 fps with Windows' built-in encoder (no ffmpeg needed). The mouse cursor is included.
- Optional **system audio** and **microphone**, mixed into one AAC track.
- A floating panel shows the timer, with **Pause/Resume**, **Stop** and **Discard**. A dashed frame marks the recorded area. Neither appears in the video.
- Recordings land in the library (with a ▶ badge) and open in the editor for:
  - playback: Space, ←/→
  - trimming: **Mark in / Mark out** (I / O)
  - **Save MP4**, **Export GIF** (10 fps, looping, up to 800 px wide), **Save trim to library**
  - **Grab frame** (opens the current frame in the image editor), Grab Text (OCR on the current frame)
  - copying or dragging the file into other apps

**Editor**
- Tools: Select (V), Arrow (A), Line (L), Rectangle (R), Ellipse (E), Highlight (H), Pen (P), Text (T), Callout (C), Step numbers (N), Blur/pixelate (B), Spotlight (O), Stamp (K), Crop (X)
- **Quick Styles:** a gallery of style presets for each tool. Click to apply, **+** to save the current look, right-click to delete, and **⋯** to restore the defaults.
- **Stamps:** check, cross, warning, info, question, star, heart, plus/minus, next, mouse pointer, click target, and coloured badges (NEW, TODO, DONE, BUG, DRAFT, APPROVED, IMPORTANT, CONFIDENTIAL). Add your own PNG/JPG images with **+**; they are embedded in the capture.
- Every annotation stays an editable object: move, resize with handles, recolour, change thickness, size, opacity and drop shadow, bring to front or send to back, duplicate, nudge with the arrow keys
- Shift constrains lines to 45° and rectangles to squares
- Effects: borders, drop shadow, rotate
- Undo/redo (Ctrl+Z / Ctrl+Y), zoom (Ctrl+wheel, Ctrl+0 fit, Ctrl+1 actual pixels)
- **Grab Text**: OCR using the engine built into Windows
- Output: Copy All (Ctrl+C), Save As PNG/JPG/BMP/GIF/TIFF (Ctrl+S), drag the finished image straight into another app

**Library**
- Every capture is saved automatically to `Pictures\SnapForge Library` as a `.snapx` file (a zip with the original image, the annotations as JSON, and a flattened preview), so it stays editable later
- A thumbnail tray along the bottom of the editor. Hover a thumbnail and click its **✕** to delete it (goes to the Recycle Bin), or right-click to copy it, show it in Explorer, or delete it.
- Open or drag in any PNG/JPG to annotate it

## Preferences (File > Preferences, or the tray menu)
- **General:**
  - Run SnapForge when Windows starts (starts in the tray)
  - Theme: Dark / Light / Use Windows setting (switches live, including window title bars)
  - Library folder
- **Capture:**
  - hide SnapForge during capture, smart UI-element selection, magnifier, crosshair lines
  - video: 3-2-1 countdown, scale down to 1080p, GPU encoding (off by default), quality (15/30/60 fps)
- **Editor:** default save format, JPEG quality, the folder Save As starts in, zoom when opening (fit / 100%), text font, library tray on/off, delete confirmation
- **Hotkeys:**
  - every hotkey can be changed or set to None
  - duplicates are rejected, and keys taken by another app are flagged
  - Restore Defaults

The capture window can be resized; its contents scale with it, and it remembers its size.

## Self-test

```powershell
dotnet run -- --selftest C:\temp\snapforge-test
```

Runs a capture, all annotation types, the save/load round-trip, effects and undo, and OCR, and renders the editor, launcher and overlay to PNGs. It also runs two scrolling-capture tests:
- A synthetic test with a sticky header and footer, a moving scrollbar and uneven scroll steps; the stitched result must match pixel for pixel.
- A live test that scrolls a real 150-line window and checks the stitched image with OCR. This test moves the mouse cursor, so don't touch the mouse while it runs (about 20 s).

A video-only run is available with `--selftest <dir> video`. It records a test window for about 3 s with a pause, then checks the duration, audio track, orientation, trimming and GIF export.

## Notes
- Video uses the software H.264 encoder. (Untested)

## Roadmap ideas
- Webcam overlay, click highlights and cutting out the middle of a recording
- Horizontal scrolling capture; panoramic (manual-scroll) capture
- Quick Styles (saved presets per tool), stamps, magnify, simplify
- Customisable hotkeys and capture presets
- Share targets (cloud, Slack, email)
