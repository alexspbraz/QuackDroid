# QuackDroid: the details

[← Back to the README](README.md)

A Windows app for managing an Android device over USB or Wi-Fi: files, apps, cleanup, screen and device details. It works through adb, Google's tool for Android devices. Files can also be copied without USB debugging, using the phone's File transfer mode. It can also open SD cards and USB drives plugged into the device.

## Features

### Files

- The PC and the device side by side. Copy with a button or by dragging, also from Explorer.
- Resize the Name, Size and Modified columns by dragging the line between their titles. The widths are remembered.
- Internal storage, SD cards and USB drives, each with its free space.
- Copies run in the background, one after another, with speed and time left. You can cancel one, remove waiting ones and retry failed ones.
- If files already exist, choose to replace all, replace only changed ones, or skip. A file counts as changed when the source is newer, or has the same date and a different size. A newer file at the destination is kept.
- With USB and Wi-Fi both connected, several big files are split between them, about 1.5 times as fast.
- Copy, cut and paste with Ctrl+C, X and V. Within the device this copies or moves without going through the PC, and never replaces anything: a taken name gets "(2)". Needs USB debugging.
- Double-click a file to open it. A file from the device is copied to the Windows temp folder first. Pictures, video, sound, PDF and text files open from there, read only; any other kind is only shown in Explorer.
- Rename, delete and create folders on both sides. Files deleted on the PC go to the Recycle Bin if the drive has one.
- Search inside subfolders, see folder sizes and pin the folders you use often. Right-click a folder button to unpin or hide it.
- One-click buttons and short descriptions for Android's standard folders.
- Picture thumbnails in both panes. Right-click to turn them off.
- The PC side also opens USB drives, mapped drives and network folders such as `\\server\share` (**More**, then **Open network folder**).

### Without USB debugging

A phone on USB with **File transfer** selected shows up on the Files page. You can browse, copy both ways, make folders, rename and delete. Apps, Optimize, Screen and Logs need USB debugging, and so do thumbnails, search and folder sizes. The copy runs over USB only, one file at a time. The phone answers one request at a time, so browsing it or adding another copy waits until the current file is done. When a file is replaced, the old one stays until the new copy is complete.

### Apps

- Install APKs: drop them on Home, the Apps page or the left menu, pick them with a button, or right-click them in the PC pane.
- Apps in several parts install too: a `.apks` or `.apkm` file with the parts at its top level, or a folder with `base.apk`, as **Save APK** makes.
- Installed apps with icons, names and versions: open, uninstall or save the APK. A small helper reads them on the device and is removed afterwards (`src/helper/AppNames.java`).
- My apps: add a public GitHub repository and install the APK from its newest release, matched to the device's processor.

### Optimize

- Turns off preinstalled apps from a hand-picked list. Apps that take a feature with them are listed separately, under **You lose a feature**.
- Lists for Android TV and for phones from Xiaomi (with Redmi and POCO), Samsung, Oppo, Realme, OnePlus, Motorola, vivo, iQOO, Huawei, Honor, Google Pixel, Sony, Asus, LG, Nokia, TCL, Alcatel, Lenovo, ZTE, nubia, Tecno, Infinix and itel. Other phones get the common apps.
- Apps are turned off. If the maker blocks that, a preinstalled app is removed for your user only and its data is kept (Android 11 or later). Apps that hold your own data, such as notes or health, are never removed this way. **Restore** brings the app back in both cases.
- Blocks ads with AdGuard's Private DNS (Android 9 or later); YouTube ads stay. If AdGuard can't be reached when you turn it on, the old setting comes back. Turning it off puts back the DNS setting you had before.
- Sets the animation speed. Clears app caches (not on Android 7).

### Screen and remote

- Screenshots (PNG or JPEG) and recordings, with resolution and quality choices.
- With scrcpy installed, recordings can have sound (Android 11 or later), you can choose the frame rate, and the limit is an hour instead of 3 minutes.
- Live view and control through [scrcpy](https://github.com/Genymobile/scrcpy), which the app offers to install.
- TV remote: arrows, OK, Back, Home, volume, media keys and power. Arrows, OK, Back and Home also work from the PC keyboard. While the remote is open it keeps the device awake, unless you switch that off. A small helper (`src/helper/KeyServer.java`) makes the keys respond quickly.

### Device and app

- Home has shortcuts for a screenshot, the live screen, camera photos and installing an app. Files dropped there go to the device's Download folder.
- Device details, with a button to copy them.
- Live device log (the **Logs** button on the Device page), filtered by severity, text or crashes, and saved on request.
- Ctrl+1 to 7 opens a page, F6 switches between the two file lists.
- Connect over Wi-Fi, pair by QR code or pairing code (Android 11 or later), and reconnect with one click.
- Remembers its window, folders and Wi-Fi devices. A Wi-Fi device that disconnects is reconnected, even if its port changed.
- Light, dark or system theme, accent colours, and languages ([add your own](TRANSLATING.md)).
- Updates itself from GitHub when you close it. You can turn this off. A copy you built yourself only tells you a newer version exists.

## Devices

Works with phones, tablets, handhelds and Android TV running Android 7 or later, over USB or the network.

- Android TV: turn on USB or Network debugging in Developer options and connect to the TV's IP address.
- Some phones need their maker's USB driver on Windows before they appear over USB.
- Screen recording is not available on every TV, and protected video shows as black.
- Phones and tablets with Android 10 or older have no Wireless debugging. Use USB, or connect by USB once, run `adb tcpip 5555` and then connect to its IP address. That port is not encrypted: do this only on a network you trust, and restart the phone afterwards.

The app asks before replacing or deleting anything. Deleting on the device is permanent: there is no recycle bin. On the PC, drives without a Recycle Bin (USB sticks, network drives) also delete for good, and the question says so.

Each file is copied under a temporary name (`.quackadb-….part`) and renamed when complete, so a cancelled or broken copy never damages the old file. If a file cannot be copied, it is listed at the end and the rest are still copied. Links are not copied, and names Windows does not allow are listed before the copy starts. A file that changed at the destination after you answered the question is left alone and counted as skipped.

## What it stores

No telemetry and no account.

What goes over the network:

- **Updates:** at start, the app asks GitHub for a newer version and downloads it. You can turn off the check or the download. The download is checked against the published SHA-256 and a signature only the author can make. The app is not code signed for Windows.
- **From GitHub:** asks GitHub about your listed repositories, without signing in, at most once every five minutes for each. It downloads an APK when you press Install.
- **Block ads:** sets the device, not the PC, to use AdGuard's DNS (dns.adguard-dns.com). AdGuard then sees the names the device looks up, until you turn it off. When you turn it on, the device tests it by looking up a random name at sslip.io or nip.io and pinging 1.1.1.1.
- **Reconnecting:** to find a Wi-Fi device, the app pings its local address and may search it for the open port (30000 to 60999). It does this after QR pairing and, for devices you used before, at start, for two minutes after a disconnect, and when you return to the window.
- **Tools:** adb talks to your devices. scrcpy starts for the live screen and, if installed, for recording. winget downloads either one if you agree.

In `%LOCALAPPDATA%\QuackDroid` it keeps:

- `settings.json`: window, theme, language, update choices, last folders, pinned folders, the repositories under My apps, capture choices, the keep-awake and thumbnail switches, hidden folder buttons, the last page and menu state, column widths, the folder for captures, where the last one was saved, and the addresses of the last five network devices
- `errors.log`: unexpected errors only, which can include file and device names. It is never sent anywhere; read it before you share it
- `update`: a new version that waits for the app to close. The version it replaced stays next to the exe as `.old` until a later start
- `Languages`: only if you put a translation there yourself

The device log is only kept in memory, unless you press Save to PC. A saved log can hold personal data that apps wrote: read it before you share it.

Thumbnails of pictures on the device, files you open from the device (deleted at a later start, after a day), parts of an app being installed, and an APK from GitHub on its way to the device are kept briefly in the Windows temp folder, then deleted.

## Requirements

- Windows 10 or 11
- [.NET 10 desktop runtime](https://dotnet.microsoft.com/download/dotnet/10.0), only for a build of your own: the released app includes it
- [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools) (adb). If it is missing, the app offers to install it with winget. It looks in the Android SDK folder, then in a `platform-tools` folder next to the app, then where winget puts it, then in PATH.
- [scrcpy](https://github.com/Genymobile/scrcpy/releases/latest), only for the live screen and for recordings with sound and a frame rate choice. It is a separate free program (Apache-2.0) and is not included. The app looks in a `scrcpy` folder (or the unzipped `scrcpy-win64-…` folder) next to the app, then in PATH (the app can run `winget install Genymobile.scrcpy` for you). Its window stays open when you close QuackDroid.
- Android 7 or later on the device
- USB debugging or Wireless debugging turned on in the device's Developer options, except for copying files over File transfer

## What has been tested

- File transfers: emulators with Android 7, 8 and 16 (phone) and 9 and 16 (TV), and a Retroid Pocket 6 (Android 13) over USB and Wi-Fi, including its SD card.
- Copying, renaming and deleting files, taking screenshots, recording, and saving and uninstalling apps: emulators with Android 7 and 16 (phone) and 9 (TV).
- QR code pairing was tried on a Motorola phone (Android 15). The live screen connected to two Android TVs, but a streaming app on them showed a black picture. The log page was tried on an emulator.
- The TV remote was tried on an Android TV emulator, not yet on a real TV.
- Optimize: removing and restoring apps on emulators with Android 7 and 16, ad blocking on TV emulators with Android 9 and 16, clearing caches on an emulator with Android 16. Optimize has not been used on a real device yet, and most brand lists have not been tried on a phone of that brand.
- Keeping the device awake: emulators only.
- Without USB debugging: copying, replacing, renaming and deleting were tried on a Retroid Pocket 6 (Android 13), with USB debugging on but ADB hidden from the app. Writing to its SD card worked, and so did pulling the cable during an upload, a download and a replace, then finishing with Retry. Once, Windows did not list the device again after replugging; choosing No data transfer and then File transfer on the device brought it back. Locked screens, a second phone and other devices' behaviour were only simulated. With USB debugging off, copying, replacing and renaming were tried on both its internal storage and its SD card.
- Network folders: copying was tried; signing in to a protected share was not.
- Windows high contrast: checked on the Files page only. Narrator: not tested yet.
- Copying and moving within the device, and saving and reinstalling an app: emulators with Android 7 and 16. Installing an app that really has several parts, and opening a file from a device, have not been tried.
- The app is not code signed, so Windows SmartScreen warns the first time you run it.

## Build

With the .NET 10 SDK:

```
dotnet build src -c Release
```

`QuackDroid.exe --selftest log.txt` checks the parsing, the path rules and the copy engine (between temporary folders) without a device. Adding `--device SERIAL` also writes, reads and deletes a temporary folder on each storage of that device.

In a debug build, `--demo` runs the app on invented data, without adb.

## Licence

[GPL-3.0](LICENSE).

What the Optimize lists say about each package comes from [Universal Android Debloater Next Generation](https://github.com/Universal-Debloater-Alliance/universal-android-debloater-next-generation) (GPL-3.0).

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
