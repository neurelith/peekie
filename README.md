<p align="center">
  <img src="./assets/hero.jpg" alt="The words peek and inside, with a glowing space bar between them and a red spider lily growing out of the key" width="100%">
</p>

# Peekie

Click a file in File Explorer, press <kbd>Space</kbd>, and you see what is in it. Press <kbd>Space</kbd> again and it is gone.

I made it because I kept opening files just to find out they were the wrong file.

[**Download Peekie.exe**](https://github.com/neurelith/peekie/releases/latest/download/Peekie.exe) (under 200 KB, free, MIT license)

[Install](#install) · [Keys](#keys) · [What it opens](#what-it-opens) · [Speed and size](#speed-and-size) · [How it works](#how-it-works) · [What it can't do](#what-it-cant-do) · [Build it](#build-it)

<p align="center">
  <img src="./assets/windows.jpg" alt="Five real Peekie windows on a lime background: a photo, code, a table, notes and a font" width="100%">
</p>

## Install

1. Put `Peekie.exe` in a folder where it can stay. There is no installer.
2. Double-click it. A small icon with two eyes appears near the clock.
3. Click a file and press <kbd>Space</kbd>.

Windows may say it doesn't know this app. That is because I haven't paid for a signing certificate. Click **More info**, then **Run anyway**, or [build it yourself](#build-it) from this code.

To have it ready after every restart, click the tray icon and tick **Start with Windows**. To remove Peekie, untick that, choose **Quit** and delete the file.

It needs Windows 11, and nothing else has to be installed. Windows 10 from version 1903 has the same parts inside, so it should work there too, but I haven't tried it.

If you have version 1, just run the new file. It closes the old one, and takes its place at startup if you had that on.

## Keys

| Key | What it does |
| --- | --- |
| <kbd>Space</kbd> | Look at the file. Press again to close. <kbd>Esc</kbd> closes too |
| <kbd>←</kbd> <kbd>→</kbd> | Previous or next file in the folder |
| <kbd>Enter</kbd> | Open the file in its normal app |
| <kbd>Ctrl</kbd> <kbd>C</kbd> | Copy the selected text, or the path of the file if nothing is selected |
| Mouse wheel | Zoom a picture, scroll everything else. In a PDF, hold <kbd>Ctrl</kbd> to zoom |
| <kbd>+</kbd> <kbd>-</kbd> <kbd>0</kbd> <kbd>1</kbd> | Zoom in, zoom out, fit the window, real size |
| Double-click | Switch a picture between fitted and real size |
| <kbd>W</kbd> | Wrap long lines in text and code |
| <kbd>T</kbd> | Show a document as plain text, so you can select and copy from it |
| <kbd>Tab</kbd> | Next sheet in an Excel file |
| <kbd>K</kbd> <kbd>J</kbd> <kbd>L</kbd> <kbd>M</kbd> | Pause, back 10 seconds, forward 10 seconds, mute |

The strip above the keys at the bottom of the window is your folder. Every step is a file and the green one is yours. Click anywhere on it to jump, or click any of the keys below it.

Space still types a space when you rename a file, search, or write in the address bar.

## What it opens

<p align="center">
  <img src="./assets/xray.jpg" alt="An x-ray of a closed folder. Inside are a notebook marked docx, a letter marked ttf, a cassette marked mp3, a flower marked jpg, a calculator marked xlsx, a zipper marked zip and a film strip marked mp4" width="78%">
</p>

| | |
| --- | --- |
| Pictures | png, jpg, webp, gif (moving), bmp, ico, tif, svg, psd, heic, avif |
| Video and sound | mp4, mov, mkv, webm, avi, wmv, mp3, wav, m4a, flac, ogg |
| Documents | pdf, docx, pptx, xlsx, csv, md, ipynb |
| Code and text | more than 100 endings in colour, plus txt, log, srt and any other file that turns out to be text |
| The rest | ttf and otf fonts, zip, jar, apk, epub, and folders |

Some of these need a few more words:

- HEIC and AVIF use the free picture add-ons from the Microsoft Store. If one is missing, Peekie says so. Camera RAW files go the same way, but I haven't tested any.
- Video and sound play if Windows can play them.
- Word, PowerPoint and Markdown files show their text, not the full layout. PowerPoint pictures are left out.
- Excel files show the first 2,000 rows of each sheet. Text files show the first 2 MB.
- Photoshop files need "Maximize compatibility" on when they are saved. If the preview is blank, that was off.
- For anything else you get the Windows icon, the size and the dates.

A file is never locked while you look at it. You can rename, move or delete it.

## Speed and size

I wanted this to be fine on a slow laptop, so nearly every choice in it is about using less.

<p align="center">
  <img src="./assets/fifty.jpg" alt="A photo is on screen 50 milliseconds after the space bar goes down, which is three refreshes of the screen. A quick blink takes 100. While waiting, Peekie holds 11 MB of memory and QuickLook 4.6 holds 120 MB" width="100%">
</p>

| | Version 1 | Version 2 |
| --- | --- | --- |
| A new 16 megapixel photo | 66 ms | **50 ms** |
| The first file after the window starts | 167 ms | **100 ms** |
| Memory held while waiting in the tray | 10.7 MB | **10.4 MB** |
| Memory held by the window, 30 seconds after closing | 136 MB | **42 MB** |
| Size on disk | 21.7 MB | **0.2 MB** |

Measured on 28 December 2026 on my laptop (Ryzen 5 5600H, 60 Hz screen, Windows 11). The clock stops when the photo's own colours are on the screen. Times are the middle of seven tries, and the first file is one try in each version.

From a real press of the space bar in File Explorer it is also 50 ms. When I let Peekie use only one of the processor's cores, a new photo took 67 ms. I haven't tried it on a really old laptop yet. If you have one, please tell me how it goes.

With a preview open it uses 40 to 80 MB for most files, and up to about 350 MB for video and PDF, because the players inside Windows take that much. When you close one of those, Peekie throws that window away after 30 seconds.

The QuickLook number is from the same laptop two days earlier, with version 4.6.0 waiting in the tray. QuickLook opens more kinds of files than Peekie and has plugins, so it may suit you better.

## How it works

It is one program that runs in two parts.

The first part sits in the tray and waits for the space bar. It has no window and none of the drawing code is loaded. When you press space it checks that you are in a list of files, asks File Explorer which one is selected, and sends the path to the second part.

The second part is the window. It starts when you go to File Explorer, so it is ready before you need it. It leaves after three minutes without use.

A few things keep it light:

- It is built on the .NET Framework that comes with Windows. No downloads, no extra files, no packages.
- The window is drawn by the processor. That sounds slower, but it starts in half the time and takes less than half the memory. The graphics chip is only used for video.
- A photo is decoded at the size you will see it. If you zoom in, the sharper one is loaded then.
- Only what is on screen gets drawn. A log with 40,000 lines scrolls like a short note.
- Big Excel files are read from the top and stopped early.
- The next pictures in the folder are prepared while you look at this one, unless the PC is low on memory.

There is no internet code in Peekie. It sends nothing and it doesn't check for updates. A web address inside an SVG is not followed.

Peekie follows the light or dark setting of Windows. To pick one yourself, set the environment variable `PEEKIE_THEME` to `light` or `dark`.

## What it can't do

- It works in File Explorer and on the desktop. It doesn't work inside Open and Save windows.
- Plugins, search inside a file, and editing are not there.
- SVG filters and patterns are not drawn.
- Old Office files (doc, xls, ppt) only show their icon and size.

## Build it

You need Windows and the [.NET SDK](https://dotnet.microsoft.com/download). I use version 7. It is only for building, not for running Peekie.

```
git clone https://github.com/neurelith/peekie.git
cd peekie/src
dotnet build -c Release
```

The result is `src/bin/Release/net48/Peekie.exe`.

| File | What is in it |
| --- | --- |
| `Listener.cs`, `Selection.cs` | The tray part: keys, and asking File Explorer |
| `Viewer.cs`, `View.cs`, `Theme.cs` | The window, scrolling, colours |
| `Previews/` | One file for each kind of preview. `Formats.cs` decides which one a file gets |

To add a format, write a class that extends `View` and add its ending in `Formats.cs`.

The tests open real windows and press real keys, so leave the mouse and keyboard alone while they run. They need Python.

```
pip install pytest pillow
pytest tests
```

## Something broke?

[Open an issue](https://github.com/neurelith/peekie/issues) and tell me the kind of file and what you saw. If you can share the file, even better.

The idea and the direction are mine. The code was written with AI.

[MIT license](./LICENSE), by [Neurelith](https://github.com/neurelith).
