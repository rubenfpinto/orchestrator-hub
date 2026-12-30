#!/usr/bin/env bash
# Installs, updates or removes the runner on macOS (Apple Silicon) and Linux, for the current user and without sudo.
# Run it from an extracted package, or from a copy of the repository (needs the .NET 10 SDK). It works with Bash 3.2.
set -euo pipefail

usage() {
  cat <<'TEXT'
usage: install.sh [options]              install, or update when it is already installed
       install.sh uninstall [--delete-history]

  --hub URL         address of the hub
  --code CODE       code shown by the hub in Add PC
  --data-dir PATH   Orchestrator folder, with agents.json and projects (default: ~/Orchestrator)
  --start-at-boot   Linux only: start with the machine, without waiting for the user to sign in
TEXT
}

here="$(cd "$(dirname "$0")" && pwd)"
home="${ORCHESTRATOR_RUNNER_DIR:-$HOME/.local/lib/orchestrator-runner}"
runner="$home/bin/Orchestrator.Runner"
not_configured=10

fail() { echo "$1" >&2; exit "${2:-1}"; }
state_folder() { "$runner" status | sed -n 's/^State folder: //p'; }

ask() { # ask QUESTION DEFAULT
  local answer=""
  if [ -t 0 ]; then read -r -p "$1${2:+ [$2]}: " answer; fi
  echo "${answer:-$2}"
}

uninstall() {
  [ -x "$runner" ] || fail "The runner is not installed in $home."
  local state
  state="$(state_folder)" || true
  "$runner" autostart off
  "$runner" stop-agents
  rm -rf "$home"
  if [ -n "$state" ]; then
    rm -rf "$state/program"
    if [ "${1:-}" = "--delete-history" ]; then rm -rf "$state"; else echo "Kept: $state (sessions, logs and connection to the hub)"; fi
  fi
  echo "Removed. The Orchestrator folder and the projects were not changed. Remove this PC in the hub too."
}

[ "$(id -u)" != 0 ] || fail "Run this as the user that has the logins of the agents, not as root."
case "$(uname -s)-$(uname -m)" in
  Linux-x86_64 | Linux-aarch64 | Darwin-arm64) ;;
  *) fail "This system is not supported: $(uname -sm)" ;;
esac

hub="" code="" data="" at_boot=false
if [ "${1:-}" = uninstall ]; then uninstall "${2:-}"; exit 0; fi
while [ $# -gt 0 ]; do
  case "$1" in
    --hub | --code | --data-dir) [ $# -ge 2 ] || { usage >&2; exit 2; } ;;
  esac
  case "$1" in
    --hub) hub="$2"; shift ;;
    --code) code="$2"; shift ;;
    --data-dir) data="$2"; shift ;;
    --start-at-boot) at_boot=true ;;
    -h | --help) usage; exit 0 ;;
    *) usage >&2; exit 2 ;;
  esac
  shift
done

# The new program is prepared next to the current one, which is replaced only at the end.
mkdir -p "$home"
new="$home/bin.new"
rm -rf "$new"
trap 'rm -rf "$new"' EXIT
if [ -d "$here/bin" ]; then
  cp -R "$here/bin" "$new"
else
  project="$here/../../server/Orchestrator.Runner/Orchestrator.Runner.csproj"
  [ -f "$project" ] || fail "The program is missing: extract the whole package."
  command -v dotnet >/dev/null || fail "Installing from the repository needs the .NET 10 SDK."
  echo "Building..."
  dotnet publish "$project" -c Release --use-current-runtime --self-contained -o "$new" --nologo -v q
fi
# Fails here, before anything changes, if the program cannot run on this system.
"$new/Orchestrator.Runner" status >/dev/null || [ $? = 1 ] || fail "The program does not start on this system. On Linux, check that the ICU library (libicu) is installed."

if [ -x "$runner" ]; then
  # Running agents are not interrupted.
  "$runner" autostart off
  rm -rf "$home/bin.old"
  mv "$home/bin" "$home/bin.old"
fi
mv "$new" "$home/bin"
rm -rf "$home/bin.old"

status="$("$runner" status)" || true
if [ -n "$data" ] || echo "$status" | grep -q '^Orchestrator folder: not set'; then
  [ -n "$data" ] || data="$(ask "Orchestrator folder" "$HOME/Orchestrator")"
  "$runner" setup "$data" || fail "The Orchestrator folder could not be prepared. Run this again." "$not_configured"
fi
if [ -n "$hub$code" ] || echo "$status" | grep -q '^Hub: not paired'; then
  [ -n "$hub" ] || hub="$(ask "Address of the hub (https://...)" "")"
  [ -n "$code" ] || code="$(ask "Code shown by the hub in Add PC" "")"
  "$runner" pair "$hub" "$code" || fail "This PC is not connected to the hub. Run this again with a new code." "$not_configured"
fi

"$runner" autostart on

if [ "$(uname -s)" = Linux ] && [ "$(loginctl show-user "$(id -un)" -p Linger 2>/dev/null)" != "Linger=yes" ]; then
  if [ "$at_boot" = false ] && [ -z "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then
    case "$(ask "Start with the machine, before you sign in? Recommended without a screen (y/N)" n)" in [yY]*) at_boot=true ;; esac
  fi
  if [ "$at_boot" = true ]; then
    loginctl enable-linger || echo "The runner starts when you sign in. To start it with the machine, run: sudo loginctl enable-linger $(id -un)" >&2
  fi
fi
echo "Installed in $home."
