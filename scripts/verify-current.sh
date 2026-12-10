#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
command -v dotnet >/dev/null
out=TestResults/current
mkdir -p "$out"
if git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
  git rev-parse HEAD > "$out/version.txt"
  git status --short >> "$out/version.txt"
  git diff --binary HEAD > "$out/working.diff"
  if [[ -n "$(git ls-files --others --exclude-standard)" ]]; then
    echo 'Untracked files are not included in the diff. Commit or stage them before recording evidence.' >&2
    exit 1
  fi
else
  echo 'Exported archive: no Git version. Repeat on committed project before citing results.' > "$out/version.txt"
fi
dotnet --info > "$out/dotnet-info.txt"
dotnet test gymshinary-bot.sln --logger 'console;verbosity=detailed' --logger 'trx;LogFileName=results.trx' --results-directory "$PWD/$out" 2>&1 | tee "$out/tests.txt"
if [[ -z "${GYMSHINARY_TEST_DB:-}" ]]; then
  echo 'PostgreSQL integration test was skipped: set GYMSHINARY_TEST_DB to a dedicated test database and rerun.'
fi
