#!/bin/sh
# Compile the WinUI surface the shell uses, against the real SDK. The packaging step needs Windows binaries,
# so this fails only on a C# error (error CS...) and ignores the packaging tool it cannot run here.
set -e
# Where this script lives, captured before the cd below: the stub writer and the file it writes are named relative to it.
HERE="$(cd "$(dirname "$0")" && pwd)"
cd "$HERE/api-check"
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

# The rule for the list below, in main's words: if this check starts failing on a name, fix the stub so the name exists
# and is typed. Never widen the ignore list to make it pass, and if a widening ever looks genuinely right, bring the exact
# line and the reason first. A gate that gets quieter to stay green is how three Windows-only breaks reached the runner in
# one day.

# The fields the XAML generator makes exist here too, typed from the element each one sits on. Without them a name the
# generator would define is CS0103 on Linux, and a compiler that cannot type the left side of an expression stops
# type-checking the right side: the ?? on RowsList was CS0019 on Windows and CS0103-and-nothing-else here. The stub file
# is written beside the project for the length of this check and removed on every exit path, so no other build sees it.
python3 "$HERE/xaml-stubs.py" || { echo "api-check: the XAML stubs were not written, so the window's C# would not be typed"; exit 1; }
trap 'rm -f "$HERE/../src/Downseed.App/ApiCheckStubs.g.cs"' EXIT INT TERM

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
# CS0103 ("the name X does not exist") is the noise this pass has to swallow on Linux: the XAML generator makes the
# window's fields and methods, and without Windows there is nothing to make them. But a name that is not a generated
# member at all - a control that was renamed in XAML and left behind in the code - arrives as exactly the same error,
# and reached the runner as a red Windows build. The discriminator is the XAML itself: if the name is not declared
# there as an x:Name and is not a known generated member, nothing on Windows would declare it either.
xaml_glob="../../src/Downseed.App"
# One rule for both compilations, and it is the XAML that decides: a missing name the XAML declares is the generation's
# own noise on Linux, and anything else is the code naming something nothing declares. CS0117 ("'X' does not contain a
# definition for 'Y'") was swallowed wholesale until 2026-12-22, and that swallowed a real break: FilmPageView set
# `WrapPanel.HorizontalSpacing`, which this app's own WrapPanel does not have, this gate called the window clean, and the
# shots build came back red on the runner (51147710698). On Linux the identifier resolves to a type of that name, so a
# XAML field reads as a class with no members - the same reason CS0103 appears at all.
real_errors() {
  printf '%s\n' "$1" | grep -E "error CS[0-9]{4}" | grep -vE "error CS5001" | while IFS= read -r line; do
    case "$line" in
      *"error CS0103: The name '"*)
        name=$(printf '%s' "$line" | sed -E "s/.*error CS0103: The name '([^']*)'.*/\1/")
        case " InitializeComponent Root DispatcherQueue Host " in *" $name "*) continue ;; esac
        if ! grep -qrE "x:Name=\"$name\"" "$xaml_glob"/*.xaml; then printf '%s\n' "$line"; fi
        ;;
      *"error CS0117: '"*)
        name=$(printf '%s' "$line" | sed -E "s/.*error CS0117: '([^']*)'.*/\1/")
        if ! grep -qrE "x:Name=\"$name\"" "$xaml_glob"/*.xaml; then printf '%s\n' "$line"; fi
        ;;
      *)
        printf '%s\n' "$line"
        ;;
    esac
  done
}

# CS0111 and CS0102 are the same class of breakage as the two above: a member or a type defined twice in one class.
# They cannot come from XAML generation either, and on 2026-12-15 a duplicated method reached main and came back as a
# red shots job: this list did not name the error, so the pass that exists to catch a broken window called it clean.
# CS0176 (a static member reached through an instance) is the newest member of this list: on 2026-12-16 it reached the
# runner as a red windows build while this pass called the window clean. XAML generation cannot produce it - it is
# about how a member that exists is called - so it belongs with the others.
# CS0136 (a local declared in an enclosing scope) is on the list by name as well as by the CS1xxx family, because it
# reached the runner on 2026-12-17 while this pass called the window clean: a method that also has CS0103 noise from the
# missing XAML generation can stop before the declaration-space check runs, so the family rule does not always fire.
# CS0133 (an assigned value must be constant) joined on 2026-12-20: `const double lineHeight = Sizes.Label + 7` passed
# this pass and failed the Windows build on the runner, because the list above is a list of codes somebody remembered.
# The rule is the other way round now: every compiler error is real unless it is one of the two the missing XAML
# generation makes (CS0103 for a generated member, CS5001 for the entry point), so a code nobody has seen yet still
# stops the push.
real=$(real_errors "$syntax")
if [ -n "$real" ]; then
  printf '%s\n' "$real" | head -10
  exit 1
fi

# The shots build is a second compilation of the same window with DOWNSEED_SHOTS defined, and it is the one the runner
# actually uses for every frame. It has its own code (the saved-answer workflow) that the ordinary build never sees, so a
# method removed from that file broke the shots job twice in one morning while every other gate stayed green. Signature
# and interface errors are real there: they cannot come from the missing XAML generation.
shots=$("$DOTNET" build ../../src/Downseed.App/Downseed.App.csproj -t:ResolveReferences\;CoreCompile \
  -p:EnableWindowsTargeting=true -p:Platform=x64 -p:WindowsAppSDKSelfContained=false -p:DefineConstants=DOWNSEED_SHOTS --nologo 2>&1 || true)
if [ -z "$shots" ]; then
  echo "api-check: the shots build printed nothing, so the shots sources were not compiled" >&2
  exit 1
fi
# The shots build has its own rule now: every error is real unless it is the missing XAML generation's noise. It was a
# list before, and CS0104 (an ambiguous name between Downseed.Site.FileInfo and System.IO.FileInfo, in code only the
# shots build compiles) reached the runner red on 2ae2f27 while this pass called the window clean.
shoterr=$(real_errors "$shots")
# CS0117 against a name the XAML declares is the same Linux noise as CS0103: without generation the identifier resolves
# to a type of that name instead of a field, and the error reads "'SearchPage' does not contain a definition for
# 'Children'" - a real field on Windows, a class name here. Only the names the XAML does not declare are real.
if [ -n "$shoterr" ]; then
  real_shot=""
  while IFS= read -r line; do
    [ -z "$line" ] && continue
    type=$(printf '%s\n' "$line" | sed -nE "s/.*error CS0117: '([^']*)'.*/\1/p")
    if [ -n "$type" ] && grep -qrE "x:Name=\"$type\"" "$xaml_glob"/*.xaml; then continue; fi
    real_shot="$real_shot$line
"
  done <<EOF
$shoterr
EOF
  if [ -n "$real_shot" ]; then
    echo "api-check: the shots build does not compile:" >&2
    printf '%s' "$real_shot" | head -10 >&2
    exit 1
  fi
fi

# The line says what it proved and what it did not. A green line that reads "the app builds" is a gate promising
# more than it checks: this one compiles the C# against the WinUI surface and never runs the XAML compiler, so a
# XAML error (a theme dictionary declared after the keys, a renamed x:Name) reaches the runner as a red build.
echo "api-check: the C# compiles against the WinUI surface. XAML compile is proven on the runner only."
