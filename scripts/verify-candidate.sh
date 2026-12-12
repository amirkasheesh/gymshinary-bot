#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
: "${GYMSHINARY_DB_PASSWORD:?Set a dedicated test password outside Git}"
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-gymshinary-ek3}"
export GYMSHINARY_DB_PORT="${GYMSHINARY_DB_PORT:-55439}"
export GYMSHINARY_HTTP_PORT="${GYMSHINARY_HTTP_PORT:-18089}"
test -z "$(git status --porcelain)" || { echo 'Commit the candidate first' >&2; exit 1; }
out=evidence/raw/final
mkdir -p "$out"
# Keep old evidence; a new final run must not mix several TRX files.
if [ -d "$out/s08/tests" ]; then mv "$out/s08/tests" "$out/s08/tests.previous.$(date -u +%s)"; fi
EVIDENCE_DIR="$out/s08" bash scripts/verify-docker.sh
docker build --target verification -t gymshinary:verification . > "$out/verification-build.log" 2>&1
EVIDENCE_DIR="$out/s09" bash scripts/scan-static.sh
EVIDENCE_DIR="$out/s11" bash scripts/scan-components.sh
# No build between image scanning and DAST: verify the exact same production image.
GYMSHINARY_DAST_NO_BUILD=1 EVIDENCE_DIR="$out/s12" bash scripts/verify-dast.sh
EVIDENCE_DIR="$out/backup" bash scripts/verify-backup.sh
python3 scripts/final-report.py
python3 scripts/evidence-metadata.py "$out"
