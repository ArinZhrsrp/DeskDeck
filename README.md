# DeskDeck

A desk panel on your phone for your computer:

- **PC**: CPU, GPU, memory, network, and what is playing (with play/pause/next).
- **Windows**: the windows on each monitor, in the order the monitors stand on your desk; one tap moves a window to another monitor and fills it (not full screen).
- **Tabs**: the open Chrome, Edge or Brave windows as cards, with their tabs; tap a tab to show it on the computer.

Phones connect over Wi-Fi (or Tailscale) only, after pairing once with a 6-digit PIN (or a QR code), in the app or straight from the phone's browser (Add to Home Screen, no app install). Nothing goes through the internet.

DeskDeck builds on [PhoneBox](https://github.com/ersinkoc/phonebox) (MIT, see `LICENSE.phonebox`): its Android and iOS apps are used, renamed, with DeskDeck's own web panel, and DeskDeck's agent speaks the same pairing and HTTPS exchange they expect.

## Layout

| Folder | What |
|---|---|
| `agent/DeskDeck.Agent` | The computer side (.NET 10, macOS and Windows): settings page for pairing (PIN or QR code), HTTPS API for the phone |
| `agent/DeskDeck.Agent.Tests` | Its tests |
| `android/app/src/main/assets/www` | The phone panel (`index.html`, `panel.css`, `panel.js`), shared by Android and iOS |
| `android/` | The Android app (package `my.deskdeck.app`) |
| `ios/PhoneBox/` | The iOS app (bundle `my.deskdeck.ios`), generated with XcodeGen |

## Install the agent

Needs the .NET 10 SDK. Like PhoneBox's setup, this builds the agent, installs it, starts it, and asks whether to start it at every login (yes by default):

```sh
./setup.sh                  # macOS: installs in ~/Library/Application Support/DeskDeck/app, log in ~/Library/Logs/DeskDeck
./setup.sh --no-autostart   # install without starting at login
./setup.sh --uninstall      # stop and remove it
```

```powershell
powershell -ExecutionPolicy Bypass -File setup.ps1               # Windows: %LOCALAPPDATA%\DeskDeck\app, no admin
powershell -ExecutionPolicy Bypass -File setup.ps1 -Uninstall
```

Start at login can be switched on or off later on the settings page (**Mula bila login**), like the Start at Login item in PhoneBox's menu bar. It is the same login entry setup makes (macOS: `~/Library/LaunchAgents/my.deskdeck.agent.plist`, Windows: the user's Run key), and it starts the agent that is running when you switch it on.

### The Android app over USB

With the Android SDK and a JDK on the computer, setup also builds the Android app and keeps it beside the agent (`phone/DeskDeck.apk`). Then, as PhoneBox's setup does, it installs the app with adb on a phone plugged in over USB, so the phone's own blocks on apps from outside the Play Store (unknown sources, Samsung's Auto Blocker, Vivo's account password) do not apply:

1. On the phone: **Developer options › USB debugging** on (Vivo, Xiaomi, OPPO: **Install via USB** too). Plug it in and tap **Allow** on "Allow USB debugging?".
2. Run setup and answer yes to "Install the DeskDeck app on … (USB)?", or press **Pasang DeskDeck** in the settings page's **Pasang app Android (kabel USB)** card.

Setup asks for each phone; `--yes` / `-Yes` never installs on a phone. adb comes from the Android SDK, Homebrew (`brew install android-platform-tools`) or the PATH (`DESKDECK_ADB` overrides). The app opens on the phone when it is installed; pair it with a PIN.

Pairings are kept across installs and uninstalls. On a Mac, a newly installed agent is a new program for macOS: allow it in Accessibility again. On Windows, allow DeskDeckAgent on Private networks if the firewall asks.

For development, run it from the source instead (stop the installed one first, both use port 8775):

```sh
dotnet run --project agent/DeskDeck.Agent
```

## Pair a phone

Open <http://127.0.0.1:8775> on the computer and choose **Pair dengan PIN**. In the phone app choose **Pair with PIN** (Android opens it by itself until a computer is paired; later, tap the connection name at the top left of the panel; iOS: ⋯ › Pair another computer). Pick the computer, type the PIN, and check that the check code on the phone matches the one on the computer.

The phone finds the computer with Bonjour (`_deskdeck._tcp`) and never sends the PIN: it sends an HMAC of the PIN over the certificate fingerprint it pinned, which the agent checks against its own certificate. A PIN works once, for 2 minutes, and is dropped after 5 wrong tries.

If the phone does not find the computer (some networks block Bonjour), choose **Tunjuk QR untuk pair** and scan the code instead, or paste the link in the app. Phones use port 8776.

On a Mac, allow the agent in **System Settings › Privacy & Security › Accessibility** (moving windows) and **Automation** (browser tabs) when macOS asks. Music on a Mac reads the system's Now Playing through `nowplaying-cli` (`brew install nowplaying-cli`); without it, Spotify and Music still work.

### Use it without an app (any iPhone or Android)

The agent also serves the panel itself at `https://<computer>:8776/app/`, so a phone needs no app, no Xcode and no cable: only the same Wi-Fi. The settings page's **Guna telefon tanpa app** card shows the address as a QR code.

1. Open the address in Safari or Chrome. The certificate is DeskDeck's own, so the browser warns the first time: check that the check code on the page matches the computer's, then **Show Details › visit this website** (Safari) or **Advanced › Proceed** (Chrome).
2. iPhone: **Share › Add to Home Screen**, then open DeskDeck from the Home Screen. Android: **⋮ › Add to Home screen**.
3. Pair there with **Pair dengan PIN** from the computer. On an iPhone, a Home Screen app keeps its own storage, apart from Safari, so pair from the Home Screen icon, not in Safari.

The browser keeps the phone key in its storage and sends it with every request. Over Wi-Fi the agent serves only the panel files, the pairing hello and the PIN claim without a key; everything else needs it, and requests from other sites are refused.

#### A secure address with Tailscale (no certificate warning)

Clicking past the warning means the browser accepts any certificate, so someone on the same Wi-Fi could pose as the computer while a phone pairs. With [Tailscale](https://tailscale.com) the browser gets a real certificate instead:

1. Install Tailscale on the computer and on the phone, signed in to the same account.
2. In the Tailscale admin console, **DNS › HTTPS Certificates › Enable HTTPS** (once for the whole tailnet). This publishes the computer's `*.ts.net` name in the public Certificate Transparency logs.
3. On the settings page, press **Semak semula** (DeskDeck also checks every 2 minutes). The card then shows `https://<name>.<tailnet>.ts.net:8776/` and its QR code first.

The agent asks `tailscale cert` for the Let's Encrypt certificate and renews it 30 days before it ends. Only a connection that asks for the `ts.net` name gets it; the phone apps connect by address and keep the pinned self-signed certificate, so existing pairings keep working. On a Mac the agent runs the Tailscale app's own binary as its command line (with `TAILSCALE_BE_CLI=1`, since it is not started from a shell).

A Home Screen icon added from the `ts.net` address is a separate web app from one added from the Wi-Fi address: pair it again with a PIN.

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
cd android && ./gradlew :app:testDebugUnitTest --tests '*PinPairingTest*'
```

## Not done yet

- The Windows build compiles but has not run on a Windows PC (its Bonjour announcement and `setup.ps1` included). Its GPU reading is empty for now, and the Tabs page is macOS only.
- Pairing only over Wi-Fi or Tailscale (no USB).
