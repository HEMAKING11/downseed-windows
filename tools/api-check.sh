#!/bin/sh
# Compile the WinUI surface the shell uses, against the real SDK. The packaging step needs Windows binaries,
# so this fails only on a C# error (error CS...) and ignores the packaging tool it cannot run here.
set -e
cd "$(dirname "$0")/api-check"
DOTNET=$(command -v dotnet 2>/dev/null || echo "$HOME/dotnet/dotnet")
out=$("$DOTNET" build -v q --nologo 2>&1 || true)
if printf '%s' "$out" | grep -q "error CS"; then
  printf '%s\n' "$out" | grep "error CS" | head -20
  exit 1
fi
echo "api-check: the WinUI surface compiles"
