# DeskDeck

A desk panel on your phone for your computer:

- **PC**: CPU, GPU, memory, network, and what is playing (with play/pause/next).
- **Windows**: the windows on each monitor, in the order the monitors stand on your desk; one tap moves a window to another monitor and fills it (not full screen).
- **Tabs**: the open Chrome, Edge or Brave windows as cards, with their tabs; tap a tab to show it on the computer.

Phones connect over Wi-Fi (or Tailscale) only, after pairing once with a QR code. Nothing goes through the internet.

DeskDeck builds on [PhoneBox](https://github.com/ersinkoc/phonebox) (MIT, see `LICENSE.phonebox`): its Android and iOS apps are used, renamed, with DeskDeck's own web panel, and DeskDeck's agent speaks the same pairing and HTTPS exchange they expect.

## Layout

| Folder | What |
|---|---|
| `agent/DeskDeck.Agent` | The computer side (.NET 10, macOS and Windows): settings page with the pairing QR code, HTTPS API for the phone |
| `agent/DeskDeck.Agent.Tests` | Its tests |
| `android/app/src/main/assets/www` | The phone panel (`index.html`, `panel.css`, `panel.js`), shared by Android and iOS |
| `android/` | The Android app (package `my.deskdeck.app`) |
| `ios/PhoneBox/` | The iOS app (bundle `my.deskdeck.ios`), generated with XcodeGen |

## Run the agent

Needs the .NET 10 SDK.

```sh
dotnet run --project agent/DeskDeck.Agent
```

Then open <http://127.0.0.1:8775>, choose **Tunjuk QR untuk pair** and scan the code with the phone (or paste the link in the app). Phones use port 8776.

On a Mac, allow the agent in **System Settings › Privacy & Security › Accessibility** (moving windows) and **Automation** (browser tabs) when macOS asks. Music on a Mac reads the system's Now Playing through `nowplaying-cli` (`brew install nowplaying-cli`); without it, Spotify and Music still work.

Settings, the certificate and the phone key live in `~/Library/Application Support/DeskDeck` (macOS) or `%APPDATA%\DeskDeck` (Windows). **Lupakan semua telefon** on the settings page makes every phone pair again.

### Preview the panel in a browser

```sh
DESKDECK_PANEL_DIR=android/app/src/main/assets/www dotnet run --project agent/DeskDeck.Agent
```

Open <http://127.0.0.1:8775/panel/>. A phone in landscape is about 780 × 360.

## Build the phone apps

**Android** (JDK 17+ and Android SDK 35; Android Studio's bundled JDK works):

```sh
cd android && ./gradlew assembleDebug
adb install -r app/build/outputs/apk/debug/app-debug.apk
```

**iOS** (Xcode and `brew install xcodegen`):

```sh
cd ios/PhoneBox && xcodegen generate && open PhoneBox.xcodeproj
```

For the Simulator from the command line, sign locally so the app can keep its pairing in the Keychain:

```sh
xcodebuild -project PhoneBox.xcodeproj -scheme PhoneBox -sdk iphonesimulator -destination 'generic/platform=iOS Simulator' -derivedDataPath build CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM= build
```

## Tests

```sh
dotnet test agent/DeskDeck.Agent.Tests
swift test --package-path ios/PhoneBox/PhoneBoxKit
```

## Not done yet

- The Windows build compiles but has not run on a Windows PC. Its GPU reading is empty for now, and the Tabs page is macOS only.
- Pairing only over Wi-Fi or Tailscale (no USB).
