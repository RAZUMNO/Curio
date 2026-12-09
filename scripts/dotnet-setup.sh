#!/usr/bin/env bash
# Install the .NET SDK pinned in global.json when it is missing (fresh cloud containers).
# Safe to run repeatedly. Installs to /usr/local/share/dotnet when writable, else ~/.dotnet.
set -euo pipefail
cd "$(dirname "$0")/.."

if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks | grep -q '^10\.0\.'; then
  dotnet --version
  exit 0
fi

dir=/usr/local/share/dotnet
if ! mkdir -p "$dir" 2>/dev/null || [ ! -w "$dir" ]; then
  dir="$HOME/.dotnet"
fi

installer="$(mktemp)"
curl -sSL https://dot.net/v1/dotnet-install.sh -o "$installer"
bash "$installer" --jsonfile global.json --install-dir "$dir" >/dev/null
rm -f "$installer"

if [ -w /usr/local/bin ]; then
  ln -sf "$dir/dotnet" /usr/local/bin/dotnet
  dotnet --version
else
  echo "Add to PATH: export DOTNET_ROOT=$dir PATH=$dir:\$PATH"
  "$dir/dotnet" --version
fi
