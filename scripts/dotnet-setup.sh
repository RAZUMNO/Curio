#!/usr/bin/env bash
# Install the .NET SDK pinned in global.json when it is missing (fresh cloud containers).
# Safe to run repeatedly. Installs to /usr/local/share/dotnet when writable, else ~/.dotnet.
set -euo pipefail
cd "$(dirname "$0")/.."

# Run from the repo root, `dotnet --version` fails unless the SDK global.json asks for is present.
# A suitable SDK already on PATH is left untouched.
if version="$(dotnet --version 2>/dev/null)"; then
  echo "$version"
  exit 0
fi

dir=/usr/local/share/dotnet
if ! mkdir -p "$dir" 2>/dev/null || [ ! -w "$dir" ]; then
  dir="$HOME/.dotnet"
fi

if ! "$dir/dotnet" --version >/dev/null 2>&1; then
  installer="$(mktemp)"
  trap 'rm -f "$installer"' EXIT
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$installer"
  bash "$installer" --jsonfile global.json --install-dir "$dir" >/dev/null
fi

if [ -w /usr/local/bin ]; then
  ln -sf "$dir/dotnet" /usr/local/bin/dotnet
  # Best effort: lets built apphosts (./bin/.../app) find the runtime without DOTNET_ROOT.
  { mkdir -p /etc/dotnet && echo "$dir" > /etc/dotnet/install_location; } 2>/dev/null ||
    echo "Note: could not write /etc/dotnet/install_location; built apps need DOTNET_ROOT=$dir" >&2
  dotnet --version
else
  echo "Add to PATH: export DOTNET_ROOT=$dir PATH=$dir:\$PATH"
  "$dir/dotnet" --version
fi
