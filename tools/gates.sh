#!/bin/sh
# Every gate, in the order CI runs them. One command, so a gate is not something to remember.
#
# Written after two red pushes in one session, both from running the gates I remembered instead of the gates that
# exist: a doc comment with a hex colour in it passed api-check and failed style-check, and the run that was meant to
# prove a fix proved only that the gates were skipped.
#
# Usage: sh tools/gates.sh
set -e
echo "== style-check";      python3 tools/style-check.py
echo "== a11y-check";       python3 tools/a11y-check.py .
echo "== a11y fixtures";   python3 tools/a11y-check.py . --fixtures-only
echo "== text-line-check";  python3 tools/text-line-check.py
echo "== size-literal-check"; python3 tools/size-literal-check.py
echo "== color-literal-check"; python3 tools/color-literal-check.py
echo "== copy-check";       python3 tools/copy-check.py
echo "== placeholder-check"; python3 tools/placeholder-check.py
echo "== bind-check";       python3 tools/bind-check.py
echo "== resource-check";   python3 tools/resource-check.py
echo "== control-accent-check"; python3 tools/control-accent-check.py
echo "== handler-check";    python3 tools/handler-check.py
echo "== host-source-check"; python3 tools/host-source-check.py
echo "== api-check";        sh tools/api-check.sh 2>&1 | grep -q "api-check: the C# compiles" || { echo "api-check failed"; exit 1; }
echo "== engine-test-list"; python3 tools/engine-test-list-check.py
echo "== core tests";       "$HOME/dotnet/dotnet" test tests/Downseed.Core.Tests --nologo
echo "== site tests";       "$HOME/dotnet/dotnet" test tests/Downseed.Site.Tests --nologo
echo "gates: all green"
python3 tools/shard-check.py
