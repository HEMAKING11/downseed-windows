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
# The API surface is not the shell, so a syntax error in ShellView.xaml.cs used to reach the runner and come
# back as a cascade of XAML type errors. Compiling the App's own sources needs the XAML-generated fields, which
# only the Windows toolchain produces - so this pass ignores the missing-name errors (CS0103/CS0119/CS5001) and
# fails on syntax errors (CS1xxx) only. That is exactly the class that broke a run: an unmatched brace.
syntax=$("$DOTNET" build ../../src/Downseed.App/Downseed.App.csproj -t:ResolveReferences\;CoreCompile \
  -p:EnableWindowsTargeting=true -p:Platform=x64 -p:WindowsAppSDKSelfContained=false --nologo 2>&1 || true)
if printf '%s' "$syntax" | grep -qE "error CS1[0-9]{3}"; then
  printf '%s\n' "$syntax" | grep -E "error CS1[0-9]{3}" | head -10
  exit 1
fi

echo "api-check: the WinUI surface compiles"
