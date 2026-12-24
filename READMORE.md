# QuackDroid: the details

[← Back to the README](README.md)

ADB file explorer and tools for Windows: files, apps, screen and device details, over USB or Wi-Fi. It uses adb, so it also reaches SD cards and USB drives.

## Features

- Home: take a screenshot, show the screen, open the camera photos, install an app, or drop files to send them to Download
- This PC and the device side by side: copy either way with a button or by dragging
- Browse internal storage, SD cards and USB drives, with the free space of each
- Drop files and folders from Explorer to upload them
- Install APKs: drop them on Home, on the Apps page or on the menu at the far left, choose them with a button, or right-click them in the PC pane
- When files exist: replace all, only the changed ones, or skip. "Only changed" takes a newer date, or another size with the same date; a file that is newer at the destination stays, and the question says how many there are
- Picks up the window, the folders and the Wi-Fi devices where you left them; a Wi-Fi device that dropped is connected again, also when its port has changed
- Copies run in the background, one after another, with speed and time left; browse on while they do
- Rename, delete and create folders on both sides; on the PC, deleted items go to the Recycle Bin where the drive has one
- Picture previews in both panes (right-click to turn them off)
- Cancel one copy, drop queued ones, and retry what failed
- My apps: add your public GitHub repositories and install the APK of their newest release that has one with one click, picked for the device's processor
- List the apps you installed, open them on the device, uninstall them or save their APK
- Updates itself from GitHub releases when you close it (can be turned off). Only the released exe does, in a folder it may write to; a build of your own only says there is a newer version
- App icons, names, package names and versions in the app list, read by a small helper that is copied to the device, run and removed (`src/helper/AppNames.java`)
- Screenshot (PNG or JPEG, full or smaller) and record the device's screen into a folder you choose, with resolution and quality choices and a preview of the last capture
- With scrcpy installed, recordings have sound (Android 11 or later; the device itself is silent meanwhile), a frame rate choice and last up to an hour instead of 3 minutes
- Show and control the device's screen live, through [scrcpy](https://github.com/Genymobile/scrcpy), a separate program the app offers to install
- A remote control for Android TV and Google TV (or any device): arrows, OK, Back, Home, volume, media keys and power, with the PC keyboard too. A small helper (`src/helper/KeyServer.java`) runs on the device while the remote is open, so keys are quick
- Read the device's log as it is written, by severity, by text or only the crashes, and save what is shown
- Copy from anything Windows can open: USB drives, mapped network drives, and `\\server\share` folders (More, then Open network folder). Network locations and Quick access network folders are listed under This PC
- With a device connected by USB and Wi-Fi at once, several big files are shared between the two, about 1.5 times as fast. One file, or two of similar size, goes over USB as before
- Search inside subfolders, add up folder sizes and pin favourite folders (right-click a folder button to unpin it, or to hide a built-in one)
- Device details: Android and security update, processor, memory, screen, battery, storage and more, with a button to copy them
- One-click buttons for the usual folders on both sides (on the device: those of the storage you are in), plus your pinned ones
- Plain descriptions of Android's standard folders, and Up leads from a storage to the list of drives (with only one storage it stops there) instead of wandering into system folders
- Light, dark or system theme, and a choice of accent colours
- Connect over Wi-Fi, pair by scanning a QR code or typing a code (Android 11 or later for pairing), and go back to devices used before with one click
- Choose a language in Settings; [add a translation](TRANSLATING.md) with a single file

## Devices

Meant for Android 7 or newer: phones, tablets, handhelds and Android TV, over USB or the network.

- Android TV: turn on USB or Network debugging in Developer options and connect to the TV's IP address.
- Some phones need their maker's USB driver on Windows before they appear over USB.
- Screen recording is not available on every TV, and protected video shows as black.
- Phones and tablets with Android 10 or older have no Wireless debugging. Use USB, or connect it by USB once, run `adb tcpip 5555` and then connect to its IP address.

It asks before replacing or deleting anything. Deleting on the device is permanent: there is no recycle bin. On the PC, drives without a Recycle Bin (USB sticks, network drives) also delete for good, and the question says so.

Each file is copied under a temporary name (`.quackadb-….part`) and renamed when complete, so a cancelled or broken copy never costs the old file. If a file cannot be copied it is listed at the end and the rest carry on. Links are not copied, and names Windows does not allow are listed before the copy starts. A file that changed at the destination after you answered the question is left alone and counted as skipped.

## What it stores

No telemetry, no account. Unless you turn it off in Settings, the app asks GitHub at start whether there is a newer version, and downloads it from this project's releases, unless you turn that off too. The download is checked against the SHA-256 published next to it, which catches a damaged file, not a tampered release: the app is not code signed. The Get apps view on the Apps page asks GitHub about the repositories listed there, without signing in, each time it is opened (at most every five minutes for each), and downloads an APK when you press Install. The app itself talks to adb, which talks to your devices, and starts scrcpy when you ask for the live screen or, if it is installed, a recording. Two things go further. To connect after pairing by QR code, and to bring back a device you connected to over the network before, it pings that device's own local address and may look for its open port there (30000 to 60999); it does the second at start, for two minutes after a device drops, and when you come back to the window. And if you agree to install adb or scrcpy it runs winget, which downloads it. In `%LOCALAPPDATA%\QuackDroid` it keeps:

- `settings.json`: window, theme, language, update choices, last folders, pinned folders, the repositories under My apps, capture choices, the folder for captures, where the last one was saved, and the addresses of the last five network devices
- `errors.log`: unexpected errors only, which can include file and device names. It is never sent anywhere; read it before you share it
- `update`: a new version that waits for the app to close. The version it replaced stays next to the exe as `.old` until a later start
- `Languages`: only if you put a translation there yourself

The device log is only kept in memory, unless you press Save to PC. A saved log can hold personal data that apps wrote: read it before you share it.

Previews of pictures on the device, a screenshot on its way to your folder, and an APK from GitHub on its way to the device are kept in the Windows temp folder for a moment and deleted.

## Requirements

- Windows 10 or 11
- [.NET 10 desktop runtime](https://dotnet.microsoft.com/download/dotnet/10.0), only for a build of your own: the released zip includes it
- [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools) (adb). If it is missing, the app offers to install it with winget. It looks in the Android SDK folder, then in a `platform-tools` folder next to the app, then where winget puts it, then in PATH.
- [scrcpy](https://github.com/Genymobile/scrcpy/releases/latest), only for the live screen and for recordings with sound and a frame rate choice. It is a separate free program (Apache-2.0) and is not included. The app looks in a `scrcpy` folder (or the unzipped `scrcpy-win64-…` folder) next to the app, then in PATH (the app can run `winget install Genymobile.scrcpy` for you). Its window stays open when you close QuackDroid.
- Android 7 or later on the device
- USB debugging or Wireless debugging turned on in the device's Developer options

## Tested, and not yet

- File transfers: emulators with Android 7, 8 and 16 (phone) and 9 and 16 (TV), and a Retroid Pocket 6 (Android 13) over USB and Wi-Fi, including its SD card.
- Copying, renaming, deleting, screenshots, recording and saving and uninstalling apps in the app: emulators with Android 7 and 16 (phone) and 9 (TV).
- QR code pairing was tried on a Motorola phone (Android 15). The live screen connects to two Android TVs; a streaming app on them showed a black picture. The log page was tried on an emulator.
- The TV remote was tried on an Android TV emulator, not yet on a real TV.
- Network folders: copying was tried; signing in to a protected share was not.
- Windows high contrast: checked on the Files page only. Narrator: not tested yet.
- The app is not code signed, so Windows SmartScreen warns the first time you run it.

## Build

With the .NET 10 SDK:

```
dotnet build src -c Release
```

`QuackDroid.exe --selftest log.txt` checks the parsing, the path rules and the copy engine (between temporary folders) without a device. Adding `--device SERIAL` also writes, reads and deletes a temporary folder on each storage of that device.

`--demo` runs a debug build on invented data, without adb.

## Licence

[GPL-3.0](LICENSE).

The released exe includes the .NET runtime (MIT); its licence and notices come with the zip and the installer as `dotnet-LICENSE.txt` and `dotnet-ThirdPartyNotices.txt`.

The pairing QR code is drawn by [QRCoder](https://github.com/codebude/QRCoder), which is included under the MIT licence:

```
The MIT License (MIT)

Copyright (c) 2013-2018 Raffael Herrmann

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```
