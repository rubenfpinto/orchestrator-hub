#!/usr/bin/env bash
# Builds the runner package for macOS or Linux: the program and install.sh in one .tar.gz, with its SHA-256.
# usage: build.sh [--version X.Y.Z] [--rid linux-x64|linux-arm64|osx-arm64] [--output FOLDER]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
project="$here/../../server/Orchestrator.Runner/Orchestrator.Runner.csproj"
output="$here/dist"
version=""
rid=""

while [ $# -gt 0 ]; do
  case "$1" in
    --version) version="$2" ;;
    --rid) rid="$2" ;;
    --output) output="$2" ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
  shift 2
done

if [ -z "$rid" ]; then
  case "$(uname -s)-$(uname -m)" in
    Linux-x86_64) rid=linux-x64 ;;
    Linux-aarch64) rid=linux-arm64 ;;
    Darwin-arm64) rid=osx-arm64 ;;
    *) echo "This system is not supported: $(uname -sm)" >&2; exit 1 ;;
  esac
fi
[ -n "$version" ] || version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$project")"

mkdir -p "$output"
output="$(cd "$output" && pwd)"
name="orchestrator-runner-$version-$rid"
staging="$(mktemp -d)"
trap 'rm -rf "$staging"' EXIT
dotnet publish "$project" -c Release -r "$rid" --self-contained "-p:Version=$version" -p:PublishReadyToRun=true -o "$staging/$name/bin" --nologo -v q
cp "$here/install.sh" "$staging/$name/"
chmod 755 "$staging/$name/install.sh" "$staging/$name/bin/Orchestrator.Runner"
tar -czf "$output/$name.tar.gz" -C "$staging" "$name"
cd "$output"
if command -v sha256sum >/dev/null; then sha256sum "$name.tar.gz"; else shasum -a 256 "$name.tar.gz"; fi > "$name.tar.gz.sha256"
echo "$output/$name.tar.gz"
