#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
: "${GYMSHINARY_DB_PASSWORD:?Set an isolated test database password}"
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-gymshinary-ek3}"
export GYMSHINARY_DB_PORT="${GYMSHINARY_DB_PORT:-55439}"
export GYMSHINARY_HTTP_PORT="${GYMSHINARY_HTTP_PORT:-18089}"
export GYMSHINARY_TELEGRAM_ENABLED=false
export GYMSHINARY_DAST_A="$(python3 -c 'import secrets;print(secrets.token_hex(24))')"
export GYMSHINARY_DAST_B="$(python3 -c 'import secrets;print(secrets.token_hex(24))')"
export GYMSHINARY_DAST_OPERATOR="$(python3 -c 'import secrets;print(secrets.token_hex(24))')"
out="${EVIDENCE_DIR:-evidence/raw/s12}"
mkdir -p "$out"
if [ "${GYMSHINARY_DAST_NO_BUILD:-0}" = 1 ]; then
  docker compose --profile verification up -d --wait --no-build db app verification > "$out/build.log" 2>&1
else
  docker compose --profile verification up -d --wait --build db app verification > "$out/build.log" 2>&1
fi
name="${COMPOSE_PROJECT_NAME}-zap"
cleanup() { docker logs "$name" > "$out/zap.log" 2>&1 || :; docker rm -f "$name" >/dev/null 2>&1 || :; docker compose --profile verification stop verification >/dev/null 2>&1 || :; }
trap cleanup EXIT
docker run --rm -d --name "$name" --network "${COMPOSE_PROJECT_NAME}_default" \
  -p 127.0.0.1:18092:8090 ghcr.io/zaproxy/zaproxy@sha256:d0fa70b1d435b883ed66ab97f8b50a5406dc75e9fbaeef80a8884293c8f9437c \
  zap.sh -daemon -host 0.0.0.0 -port 8090 -config api.disablekey=true \
  -config 'api.addrs.addr.name=.*' -config api.addrs.addr.regex=true \
  -config autoupdate.checkOnStart=false -config autoupdate.installAddonUpdates=false > "$out/zap-container-id.txt"
python3 scripts/dast-requests.py "$out"
python3 - "$out" <<'PY'
import json,sys
from pathlib import Path
p=Path(sys.argv[1]); s=json.loads((p/'summary.json').read_text())
assert s['passed'] and s['production_nosniff']=='nosniff',s
alerts=sum((json.loads((p/f'zap-{mode}.json').read_text())['alerts'] for mode in ['anonymous','authenticated']),[])
assert not [a for a in alerts if a['risk'] in ['Medium','High']], 'Review significant DAST alerts'
PY
docker logs "$name" > "$out/zap.log" 2>&1
docker image inspect gymshinary:local --format '{{.Id}}' > "$out/production-image-id.txt"
docker image inspect gymshinary:verification --format '{{.Id}}' > "$out/verification-image-id.txt"
python3 scripts/evidence-metadata.py "$out"
