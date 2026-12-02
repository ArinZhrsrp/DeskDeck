#!/bin/bash
# DeskDeck setup for macOS, like PhoneBox's: builds the agent, installs it in ~/Library/Application Support/DeskDeck/app,
# starts it, and (asked, yes by default) starts it at every login.
#   ./setup.sh                  install or update
#   ./setup.sh --yes            no questions (start at login: yes)
#   ./setup.sh --no-autostart   do not start DeskDeck at login
#   ./setup.sh --uninstall      stop it, remove it and its login item (pairings are kept)
# Start at login can also be switched on the settings page (http://127.0.0.1:8775) later.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
SUPPORT="$HOME/Library/Application Support/DeskDeck"
APP="$SUPPORT/app"
LABEL="my.deskdeck.agent"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
LOGS="$HOME/Library/Logs/DeskDeck"
yes=0; autostart=1; uninstall=0

for a in "$@"; do
  case "$a" in
    -y|--yes) yes=1 ;;
    --no-autostart) autostart=0 ;;
    --uninstall) uninstall=1 ;;
    -h|--help) sed -n '2,8p' "$0"; exit 0 ;;
    *) echo "Unknown option $a (see --help)"; exit 1 ;;
  esac
done

[ "$(uname)" = Darwin ] || { echo "This is the macOS setup; on Windows run setup.ps1."; exit 1; }
[ "$(id -u)" != 0 ] || { echo "Do not run setup with sudo: DeskDeck runs as you."; exit 1; }

ask() { # ask "question" default(y|n)
  [ "$yes" = 1 ] && { [ "$2" = y ]; return; }
  local hint="[Y/n]"; [ "$2" = n ] && hint="[y/N]"
  read -r -p "$1 $hint " r || r=""
  r="${r:-$2}"; [[ "$r" =~ ^[Yy] ]]
}

stop_agent() {
  launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
  pkill -x DeskDeckAgent 2>/dev/null || true
  local i=0
  while pgrep -x DeskDeckAgent >/dev/null 2>&1 && [ "$i" -lt 40 ]; do sleep 0.25; i=$((i + 1)); done
}

if [ "$uninstall" = 1 ]; then
  stop_agent
  rm -f "$PLIST"
  rm -rf "$APP"
  echo "DeskDeck removed. Pairings and the certificate stay in $SUPPORT (delete it to forget every phone)."
  exit 0
fi

if ! command -v dotnet >/dev/null && [ -x "$HOME/.dotnet/dotnet" ]; then
  export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
fi
command -v dotnet >/dev/null || { echo "The .NET 10 SDK is needed: https://dotnet.microsoft.com/download"; exit 1; }
case "$(uname -m)" in arm64) RID=osx-arm64 ;; *) RID=osx-x64 ;; esac

echo "==> Building the agent ($RID)"
rm -rf "$APP.new"
dotnet publish "$ROOT/agent/DeskDeck.Agent" -f net10.0 -c Release -r "$RID" --self-contained -o "$APP.new" --nologo -v quiet

echo "==> Installing"
stop_agent
if lsof -nP -iTCP:8775 -sTCP:LISTEN >/dev/null 2>&1; then
  rm -rf "$APP.new"
  echo "Something else uses port 8775 (a DeskDeck started with dotnet run?). Stop it, then run setup again."
  exit 1
fi
rm -rf "$APP" && mv "$APP.new" "$APP"
mkdir -p "$LOGS"

echo "==> Start at login"
if [ "$autostart" = 1 ] && ask "Start DeskDeck when you log in?" y; then
  mkdir -p "$(dirname "$PLIST")"
  # the same launchd agent the settings page's switch writes (LoginItem.PlistText), with a log file
  cat > "$PLIST" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>$LABEL</string>
  <key>ProgramArguments</key><array><string>$APP/DeskDeckAgent</string></array>
  <key>EnvironmentVariables</key><dict>
    <key>PATH</key><string>/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin</string>
  </dict>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict>
  <key>StandardOutPath</key><string>$LOGS/agent.log</string>
  <key>StandardErrorPath</key><string>$LOGS/agent.log</string>
</dict></plist>
EOF
  plutil -lint "$PLIST" >/dev/null
  echo "    launchd agent: $PLIST"
else
  rm -f "$PLIST"
  echo "    off (switch it on later on the settings page)"
fi

echo "==> Starting DeskDeck"
if [ -f "$PLIST" ]; then launchctl bootstrap "gui/$(id -u)" "$PLIST"
else nohup "$APP/DeskDeckAgent" >>"$LOGS/agent.log" 2>&1 & disown 2>/dev/null || true; fi

for _ in $(seq 1 15); do curl -fsS -o /dev/null http://127.0.0.1:8775/api/pair/status 2>/dev/null && break; sleep 1; done
if ! curl -fsS -o /dev/null http://127.0.0.1:8775/api/pair/status 2>/dev/null; then
  echo "DeskDeck did not answer; see $LOGS/agent.log"; exit 1
fi
echo
echo "DeskDeck is running: http://127.0.0.1:8775   (log: $LOGS/agent.log)"
echo "To move windows, allow DeskDeckAgent in System Settings › Privacy & Security › Accessibility"
echo "(a newly installed copy is a new program for macOS: allow it again even if an older one was allowed)."
open "http://127.0.0.1:8775" || true
