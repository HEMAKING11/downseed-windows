#!/bin/sh
# Compile the WinUI surface the shell uses, against the real SDK. The packaging step needs Windows binaries,
# so this fails only on a C# error (error CS...) and ignores the packaging tool it cannot run here.
set -e
cd "$(dirname "$0")/api-check"
# A gate that cannot find its compiler must say so and fail. It used to fall back to a path that does not exist on
# every machine, the build printed "not found", the error filter found no "error CS" in that, and the gate reported
# the surface as compiled without compiling anything. A silent pass is worse than no gate.
DOTNET=$(command -v dotnet 2>/dev/null || true)
if [ -z "$DOTNET" ] && [ -x "$HOME/dotnet/dotnet" ]; then DOTNET="$HOME/dotnet/dotnet"; fi
if [ -z "$DOTNET" ]; then
  echo "api-check: dotnet is not on PATH and not at ~/dotnet/dotnet, so nothing was compiled" >&2
  exit 1
fi
out=$("$DOTNET" build -v q --nologo 2>&1 || true)
if [ -z "$out" ]; then
  echo "api-check: the surface build printed nothing, so it did not run" >&2
  exit 1
fi
if printf '%s' "$out" | grep -q "error CS"; then
  printf '%s\n' "$out" | grep "error CS" | head -20
  exit 1
fi

# The API surface is not the shell, so this pass compiles the App's own sources too. That needs the XAML-generated
# fields and methods, which only the Windows toolchain produces, so a clean Linux build of the window always ends
# in a pile of missing-name errors: CS0103 for a generated field, CS0119 and CS5001 for the generated entry point,
# and CS8130 for a lambda whose parameter type came from the same generation. Those are expected here and cannot be
# fixed without Windows, so they are ignored.
#
# What is NOT expected, and is the reason this list is spelled out, is a type or namespace the code names and nothing
# defines: CS0234 (a missing member of a namespace) and CS0246 (a missing type). The XAML generation cannot cause
# either - it produces missing members of an existing class, never a missing class - so those two are real breakage
# that every other gate here would pass: the App is not in Downseed.sln, so the solution build never sees it, and this
# script used to ignore them along with the noise. A rename in Core reached the runner as a red Windows build that way.
#
# Syntax errors (CS1xxx) are also real, and were the original reason this pass exists: an unmatched brace in
# ShellView.xaml.cs used to reach the runner and come back as a cascade of XAML type errors.
syntax=$("$DOTNET" build ../../src/Downseed.App/Downseed.App.csproj -t:ResolveReferences\;CoreCompile \
  -p:EnableWindowsTargeting=true -p:Platform=x64 -p:WindowsAppSDKSelfContained=false --nologo 2>&1 || true)
# The || true matters: under set -e an assignment whose command finds nothing would end the script, which would
# make a clean build look like a failure.
if [ -z "$syntax" ]; then
  echo "api-check: the App build printed nothing, so the window's sources were not compiled" >&2
  exit 1
fi
real=$(printf '%s' "$syntax" | grep -E "error CS(0234|0246|1[0-9]{3})" || true)
if [ -n "$real" ]; then
  printf '%s\n' "$real" | head -10
  exit 1
fi

echo "api-check: the WinUI surface compiles"
