#!/usr/bin/env bash
# Run inside the ORIGINAL Git repository (not the exported ZIP). No secrets/Telegram/DB needed.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
command -v dotnet >/dev/null
command -v python3 >/dev/null
out="$PWD/TestResults/s06"
mkdir -p "$out"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
old=c639345bbf2bbfee5326154da10ff65b743ca417
fixed=637c6ff775c8f35bcbe22b71e29f57726a59e626
file=src/Gymshinary.Bot/Services/TelegramBotService.cs
mkdir "$work/fixed" "$work/before"
git archive "$fixed" | tar -x -C "$work/fixed"
cp -R "$work/fixed/." "$work/before/"
git show "$old:$file" > "$work/old.cs"
# Retain the historical test seam + project at fixed, revert only the offending log line.
python3 - "$work/old.cs" "$work/before/$file" <<'PY'
import sys
from pathlib import Path
old, before = map(Path,sys.argv[1:]); a=old.read_text(); b=before.read_text()
old_line=next(l for l in a.splitlines() if '_logger.LogInformation' in l and 'messageText' in l)
new_line=next(l for l in b.splitlines() if '_logger.LogInformation' in l and 'Обработка сообщения' in l)
assert b.count(new_line)==1
before.write_text(b.replace(new_line,old_line))
PY
diff -u "$work/fixed/$file" "$work/before/$file" > "$out/before.diff" || test "$?" -eq 1
printf 'Before: %s + test seam from %s; exact logging rollback in before.diff\nFixed: %s\n' "$old" "$fixed" "$fixed" > "$out/versions.txt"
dotnet --info > "$out/dotnet-info.txt"
set +e
(cd "$work/before"; dotnet test tests/Gymshinary.Tests/Gymshinary.Tests.csproj --filter 'FullyQualifiedName~DoesNotLogRawMessageText' --logger 'console;verbosity=detailed') 2>&1 | tee "$out/before.txt"
status=${PIPESTATUS[0]}
set -e
if [[ "$status" == 0 ]] || ! grep -Fq 'Assert.DoesNotContain() Failure' "$out/before.txt"; then
  echo 'Expected assertion failure not established; investigate before claiming evidence.' >&2
  exit 1
fi
(cd "$work/fixed"; dotnet test tests/Gymshinary.Tests/Gymshinary.Tests.csproj --filter 'FullyQualifiedName~TelegramBotServiceLoggingTests' --logger 'console;verbosity=detailed') 2>&1 | tee "$out/after.txt"
echo "Review $out/before.txt and after.txt; save sanitized evidence and actual version."
