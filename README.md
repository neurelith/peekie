<p align="center">
  <img src="./assets/peekie-hero.png" alt="Peekie Spacebar file previewer for Windows 11" width="100%" />
</p>

<div align="center">
  <p>Spacebar file previews for Windows 11 with a <code>0.31 MB</code> Win32 tray hook and instant standby wake.</p>
  <p>
    <a href="#how-it-works">How it works</a> ·
    <a href="#benchmarks">Benchmarks</a> ·
    <a href="#formats">Formats</a> ·
    <a href="#shortcuts">Shortcuts</a> ·
    <a href="#install">Install</a>
  </p>
</div>

## How it works

Windows preview tools often hold WPF visual trees and format decoders in RAM while idle. Peekie separates the keyboard hook and window host across two `.NET 7` processes with zero third-party packages.

`PeekieWatcher.exe` runs in the system tray using plain Win32 P/Invoke (`RegisterClassExW`, `Shell_NotifyIconW`, `SetWindowsHookExW`, `SetWinEventHook`) and trims its working set right after startup. Whenever File Explorer takes focus, the watcher warms cached `IShellWindows` and UI Automation COM proxies and starts `PeekieViewer.exe` cloaked offscreen (`DWMWA_CLOAK`) without stealing focus or flashing a window.

Pressing `Space` sends the selected path over a local named pipe (`Peekie_IPC_v1`). Pressing `Space` or `Esc` hides the viewer while keeping up to four preloaded image decodes warm for `30` seconds, then trims the standby working set to `9.93 MB`. After `3` minutes with no preview open, `PeekieViewer.exe` exits back to `0 MB`.

Before blocking `Space`, focus checks inspect `GetGUIThreadInfo` and ancestor window classes. File renames, the address bar, and the search box keep normal text entry, while WinUI 3 Explorer tabs run a conditional UI Automation check. Multi-tab windows resolve the active `ShellTabWindowClass` handle through `IShellBrowser.GetWindow()`, and folder enumeration plus image decodes above `3 MB` run off the UI thread.

<p align="center">
  <img src="./assets/peekie-showcase.png" alt="Peekie floating dark acrylic window previewing images, PDFs, and source code" width="100%" />
</p>

## Benchmarks

Measured on Windows 11 (`.NET 7.0`) comparing `QuickLook 4.6.0` idle memory against Peekie across cold launch, Explorer pre-warmed wake, and repeated standby cycles:

| State | QuickLook 4.6.0 | Peekie |
| --- | --- | --- |
| Idle in tray (`0` previews open) | `156.9 MB` WS / `119.9 MB` Priv | `0.25-2.68 MB` WS / `7.67-8.85 MB` Priv |
| Cold launch without Explorer pre-warm | n/a | `804.0 ms` |
| First open after Explorer pre-warm (`3640x10071` JPEG) | n/a | `73.3 ms` |
| Uncached warm open (`3640x4163` JPEG) | n/a | `46.2 ms` |
| Cached warm open (`3640x10071` JPEG / `36.6 MB` PNG) | n/a | `15.5-15.6 ms` |
| Active PDF / DOCX preview | n/a | `186.98 MB` / `197.3 MB` WS |
| Hidden standby (`30s` trim / after `3 min` idle) | `156.9 MB` WS (stays resident) | `9.93 MB` WS -> `0 MB` (`0` viewer processes) |

## Formats

Every preview opens files with `FileShare.ReadWrite | FileShare.Delete` (and `BitmapCacheOption.OnLoad` for bitmaps) so you can still rename or move files in Explorer while previewing them.

| Category | Formats | Native engine |
| --- | --- | --- |
| Images | `.png`, `.jpg`, `.jpeg`, `.webp`, `.gif`, `.bmp`, `.ico`, `.tif`, `.tiff`, extensionless magic-byte detection | `BitmapDecoder` + `BitmapImage` (`IgnoreColorProfile`, `1440x1000` fit decode with `2880px` lazy zoom upgrade, `Linear` scaling, async decode `>3 MB`, `4`-entry LRU preload) |
| Documents | `.pdf` | `Windows.Data.Pdf.PdfDocument` streamed via `FileStream` (`800-1800px` width, `2`-page LRU cache) |
| Media | `.mp4`, `.mov`, `.mkv`, `.avi`, `.webm`, `.wmv`, `.m4v`, `.mp3`, `.wav`, `.m4a`, `.aac`, `.flac`, `.ogg`, `.wma`, `.mpeg`, `.weba` | WPF `MediaElement` with a `500ms` timer paused when paused |
| Office and data | `.docx`, `.xlsx` (multi-sheet tabs), `.pptx` (slide cards), `.csv`, `.tsv` | `System.IO.Compression.ZipArchive`, `XDocument`, virtualized `DataGrid` |
| Code, fonts, and archives | `.txt`, `.md`, `.json`, `.ipynb`, source files, `.ttf`, `.otf`, `.zip`, folders | `JsonDocument`, `GlyphTypeface` waterfall, `ZipArchive`, `DirectoryInfo` |

## Shortcuts

| Key | Action |
| --- | --- |
| <kbd>Space</kbd> | Open preview for the selected Explorer or Desktop item, or hide the open preview |
| <kbd>Esc</kbd> | Hide the active preview to standby (exits after `3` minutes idle) |
| <kbd>←</kbd> / <kbd>→</kbd> | Step to the previous or next item in natural Explorer sort order |
| <kbd>↑</kbd> / <kbd>↓</kbd> | Step items on images, media, and cards; scroll inside text, PDFs, and tables |
| <kbd>Enter</kbd> | Open the file in its default Windows app and hide the preview |
| <kbd>Ctrl</kbd>+<kbd>Wheel</kbd> / <kbd>+</kbd> / <kbd>-</kbd> / <kbd>0</kbd> | Zoom in, out, or reset to fit on images and PDFs |
| <kbd>PgUp</kbd> / <kbd>PgDn</kbd> | Previous or next PDF page |
| <kbd>K</kbd> / <kbd>M</kbd> | Play/pause or mute audio and video |
| <kbd>Alt</kbd>+<kbd>Z</kbd> | Toggle word wrap in text and DOCX views |
| <kbd>Ctrl</kbd>+<kbd>C</kbd> | Copy selected text or copy file path |

## Install

Requires `.NET 7 SDK` on Windows 10 or Windows 11 (`net7.0-windows` and `net7.0-windows10.0.19041.0`):

```powershell
$out = "$env:LOCALAPPDATA\Programs\Peekie"
dotnet publish .\PeekieWatcher\PeekieWatcher.csproj -c Release -r win-x64 --self-contained false -o $out
dotnet publish .\PeekieViewer\PeekieViewer.csproj -c Release -r win-x64 --self-contained false -o $out
& "$out\PeekieViewer.exe" --self-check
& "$out\PeekieWatcher.exe"
```

Right-click the tray icon to toggle `Run at Windows Startup` (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Peekie`), open the install folder, or quit.
