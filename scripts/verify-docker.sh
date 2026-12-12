#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
: "${GYMSHINARY_DB_PASSWORD:?Set an isolated test database password outside Git}"
export GYMSHINARY_DB_PORT="${GYMSHINARY_DB_PORT:-55439}"
export GYMSHINARY_HTTP_PORT="${GYMSHINARY_HTTP_PORT:-18089}"
export GYMSHINARY_TELEGRAM_ENABLED=false
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-gymshinary-ek3}"
out="${EVIDENCE_DIR:-evidence/raw/s08}"
mkdir -p "$out"
git rev-parse HEAD > "$out/checked_commit.txt"
git diff HEAD -- src tests Dockerfile compose.yaml global.json > "$out/working-tree.patch"
docker version > "$out/docker-version.txt"
docker compose up -d --wait db
docker run --rm --network "${COMPOSE_PROJECT_NAME}_default" \
  -v "$PWD:/work" -w /work -e DOTNET_CLI_HOME=/tmp -e NUGET_PACKAGES=/work/.nuget/packages \
  -e "GYMSHINARY_TEST_DB=Host=db;Database=gymshinary;Username=gymshinary;Password=${GYMSHINARY_DB_PASSWORD}" \
  mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd \
  dotnet test gymshinary-bot.sln -c Release --logger trx --results-directory /work/"$out"/tests \
  2>&1 | tee "$out/test-output.txt"
docker compose up -d --build app 2>&1 | tee "$out/build-output.txt"
for attempt in {1..60}; do
  if curl --fail --silent "http://127.0.0.1:${GYMSHINARY_HTTP_PORT}/health" > "$out/health.json"; then break; fi
  sleep 1
done
python3 - "$out" <<'PY'
import json,sys,xml.etree.ElementTree as ET
from pathlib import Path
p=Path(sys.argv[1])
health=json.loads((p/'health.json').read_text())
assert health['status']=='running' and health['telegramEnabled'] is False
files=list((p/'tests').glob('*.trx')); assert files
for f in files:
    count=ET.parse(f).getroot().find('.//{*}Counters').attrib
    assert int(count['total'])>0 and int(count['failed'])==0 and int(count['notExecuted'])==0,count
print('Full suite including PostgreSQL and HTTP smoke: PASS')
PY
docker image inspect gymshinary:local --format '{{json .}}' > "$out/image-inspect.json"
python3 scripts/evidence-metadata.py "$out"
