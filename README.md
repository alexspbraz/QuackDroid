<div align="center">

<img src="https://raw.githubusercontent.com/alexspbraz/QuackDroid/main/src/duck-head.svg" width="112" alt="QuackDroid duck">

# QuackDroid

[<img src="https://img.shields.io/badge/Download-Windows-2563C9?style=for-the-badge" height="36" alt="Download QuackDroid for Windows">](https://github.com/alexspbraz/QuackDroid/releases/latest)

[<img src="https://storage.ko-fi.com/cdn/kofi2.png?v=3" height="36" alt="Support me on Ko-fi">](https://ko-fi.com/alexquack)

**Your Android device, on your Windows PC.**<br>
Manage files and apps, capture the screen and control a TV, over USB or Wi-Fi.

<img src="https://raw.githubusercontent.com/alexspbraz/QuackDroid/main/docs/files.png" width="820" alt="The PC and the device side by side, ready to copy">

<img src="https://raw.githubusercontent.com/alexspbraz/QuackDroid/main/docs/home.png" width="405" align="top" alt="Home: storage, shortcuts and a drop area"> <img src="https://raw.githubusercontent.com/alexspbraz/QuackDroid/main/docs/screen.png" width="405" align="top" alt="Screenshot, recording, live screen and remote control">

<img src="https://raw.githubusercontent.com/alexspbraz/QuackDroid/main/docs/optimize.png" width="820" alt="Optimize: preinstalled apps you can remove, ad blocking and animation speed">

</div>

## What it does

| | |
|---|---|
| 📁 **Files** | Your PC and device side by side. Drag to copy, with speed and time left |
| ⚡ **Faster copies** | Connect by USB and Wi-Fi together to copy several big files about 1.5 times as fast |
| 📦 **Apps** | Install and uninstall apps, save their APK files and install apps published on GitHub |
| 🧹 **Optimize** | Remove preinstalled apps, block ads and speed up animations |
| 🖥️ **Screen** | Take screenshots, record the screen and control the device from the PC with [scrcpy](https://github.com/Genymobile/scrcpy) |
| 📺 **TV remote** | Control an Android TV with your keyboard. The TV stays awake while the remote is open |
| 🔍 **Extras** | Device details, live log, file search, pinned folders, light and dark themes |

No account and no tracking. Available in English and Portuguese, and [you can add another language](TRANSLATING.md).

## Requirements

You need Windows 10 or 11, and a device with Android 7 or later.

## Install

1. Press **Download** at the top of this page and pick one file:
   - **QuackDroid-…-setup.exe** installs the app. Best for most people.
   - **QuackDroid-…-win-x64.zip** needs no install. Unzip it and open `QuackDroid.exe`.
2. If the app says **adb is missing**, press **Install adb**. adb is Google's free tool for talking to Android devices.
3. On the device, open **Settings > About** and tap **Build number** seven times. This shows **Developer options**.
4. In Developer options, turn on **USB debugging** and plug the device in. For Wi-Fi, turn on **Wireless debugging** (or **Network debugging** on a TV) and press **Connect over the network** in the app.
5. Accept the prompt on the device.

Windows may show a blue warning the first time, because the app is not code signed. Click **More info**, then **Run anyway**.

## Read more

**[READMORE.md](READMORE.md)** covers every feature, what the app saves and sends, what has been tested and how to build it.

## Licence

[GPL-3.0](LICENSE). Third-party notices are in [READMORE.md](READMORE.md#licence).
