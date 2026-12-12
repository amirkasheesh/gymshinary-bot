#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
out="${EVIDENCE_DIR:-evidence/raw/s09}"
mkdir -p "$out" .local
out="$(cd "$out" && pwd)"
targets=(src)
if [ -d tools ]; then targets+=(tools); fi
docker run --rm -v "$PWD:/src:ro" -w /src -e SEMGREP_SEND_METRICS=off \
  semgrep/semgrep:1.189.0@sha256:2408c330d17e5454690bb878ecbe48161ca20dca131c763128f0dc4b01e27d40 semgrep scan --config security/semgrep.yml \
  --json --metrics off --disable-version-check --exclude '**/obj/**' --exclude '**/bin/**' "${targets[@]}" \
  > "$out/semgrep.json" 2> "$out/semgrep.log"
python3 - <<'PY'
from pathlib import Path
import subprocess,shutil
root=Path.cwd(); dest=root/'.local/scan-tree'
if dest.exists(): shutil.rmtree(dest)
dest.mkdir()
files=subprocess.check_output(['git','ls-files','-co','--exclude-standard','-z']).decode().split('\0')
for name in set(filter(None,files)):
    p=root/name
    if p.is_file():
        target=dest/name; target.parent.mkdir(parents=True,exist_ok=True); shutil.copyfile(p,target)
PY
history="$PWD/.local/security-history.git"
if [ -d "$history" ]; then
  git -C "$history" fetch --quiet origin '+refs/*:refs/*'
else
  git clone --quiet --mirror --no-hardlinks . "$history"
fi
docker run --rm -v "$PWD/.local/scan-tree:/scan:ro" -v "$out:/out" \
  ghcr.io/gitleaks/gitleaks:v8.30.1@sha256:c00b6bd0aeb3071cbcb79009cb16a60dd9e0a7c60e2be9ab65d25e6bc8abbb7f dir /scan --redact=100 --no-banner \
  --report-format json --report-path /out/gitleaks-tree.json --exit-code 0 > "$out/gitleaks-tree.log" 2>&1
docker run --rm -v "$history:/scan:ro" -v "$out:/out" \
  ghcr.io/gitleaks/gitleaks:v8.30.1@sha256:c00b6bd0aeb3071cbcb79009cb16a60dd9e0a7c60e2be9ab65d25e6bc8abbb7f git /scan --log-opts=--all --redact=100 --no-banner \
  --report-format json --report-path /out/gitleaks-history.json --exit-code 0 > "$out/gitleaks-history.log" 2>&1
python3 - "$out" <<'PY'
from pathlib import Path
import json,sys
p=Path(sys.argv[1]); s=json.loads((p/'semgrep.json').read_text())
assert not s.get('errors'),s['errors']
summary={'semgrep_findings':len(s['results']),
         'current_tree_secret_signals':len(json.loads((p/'gitleaks-tree.json').read_text())),
         'history_secret_signals':len(json.loads((p/'gitleaks-history.json').read_text()))}
(p/'summary.json').write_text(json.dumps(summary,indent=2)+'\n')
print(json.dumps(summary))
PY
python3 scripts/evidence-metadata.py "$out"
python3 scripts/static-gate.py "$out"
