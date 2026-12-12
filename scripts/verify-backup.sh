#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
: "${GYMSHINARY_DB_PASSWORD:?Set a test database password}"
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-gymshinary-ek3}"
out="${EVIDENCE_DIR:-evidence/raw/backup}"
mkdir -p "$out" .local/backups
chmod 700 .local/backups
umask 077
dump="$PWD/.local/backups/checked.dump"
restore_db="gym_restore_$(python3 -c 'import uuid;print(uuid.uuid4().hex)')"
guard_volume="${COMPOSE_PROJECT_NAME}_backup_guard_$(python3 -c 'import uuid;print(uuid.uuid4().hex[:8])')"
cleanup() { docker compose exec -T db dropdb --if-exists -U gymshinary "$restore_db" >/dev/null 2>&1 || :; docker volume rm "$guard_volume" >/dev/null 2>&1 || :; }
trap cleanup EXIT
query="SELECT jsonb_build_object('programs',(SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM gym_programs t),'templates',(SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM gym_templates t),'sessions',(SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM gym_sessions t),'audit',(SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM gym_operator_logs t),'schema_version',(SELECT jsonb_agg(to_jsonb(t) ORDER BY version) FROM gym_schema_version t));"
docker compose exec -T db psql -U gymshinary -d gymshinary -At -c "$query" > .local/backups/source.json
docker compose exec -T db pg_dump -U gymshinary -d gymshinary -Fc --no-owner > "$dump.tmp"
mv "$dump.tmp" "$dump"
docker compose exec -T db createdb -U gymshinary "$restore_db"
docker compose exec -T db pg_restore --exit-on-error --no-owner -U gymshinary -d "$restore_db" < "$dump"
docker compose exec -T db psql -U gymshinary -d "$restore_db" -At -c "$query" > .local/backups/restored.json
# Docker Desktop bind mounts map the macOS owner's authority to the container user.
# Verify POSIX denial on a native Linux volume, not by misinterpreting that mapping.
docker volume create "$guard_volume" >/dev/null
docker run --rm --user 0:0 -v "$PWD/.local/backups:/source:ro" -v "$guard_volume:/private" alpine:3.22 \
  sh -c 'cp /source/checked.dump /private/checked.dump; chown 0:0 /private /private/checked.dump; chmod 700 /private; chmod 600 /private/checked.dump; sha256sum /private/checked.dump' \
  > "$out/protected-copy-sha256.txt"
if docker run --rm --user 65534:65534 -v "$guard_volume:/private" alpine:3.22 \
  sh -c 'cat /private/checked.dump >/dev/null' > "$out/access-check.txt" 2>&1; then
  echo 'Unauthorized read unexpectedly succeeded' >&2; exit 1
else
  grep -qi 'permission denied' "$out/access-check.txt"
fi
for action in modify delete; do
  if [ "$action" = modify ]; then command='printf changed > /private/checked.dump'; else command='rm /private/checked.dump'; fi
  if docker run --rm --user 65534:65534 -v "$guard_volume:/private" alpine:3.22 \
    sh -c "$command" > "$out/access-$action.txt" 2>&1; then
    echo "Unauthorized $action unexpectedly succeeded" >&2; exit 1
  else
    grep -qi 'permission denied' "$out/access-$action.txt"
  fi
done
docker run --rm --user 0:0 -v "$guard_volume:/private:ro" alpine:3.22 \
  sha256sum /private/checked.dump > "$out/after-denials-sha256.txt"
python3 - "$out" <<'PY'
import hashlib,json,stat,sys
from pathlib import Path
p=Path('.local/backups');out=Path(sys.argv[1])
source=json.loads((p/'source.json').read_text()); restored=json.loads((p/'restored.json').read_text())
assert source==restored
assert all(source[k] for k in ['programs','templates','sessions','audit']), 'Run the synthetic DAST scenario before backup verification'
digest=lambda x:hashlib.sha256(x.read_bytes()).hexdigest()
assert stat.S_IMODE((p/'checked.dump').stat().st_mode)==0o600
assert (out/'protected-copy-sha256.txt').read_text().split()[0]==digest(p/'checked.dump')
assert (out/'after-denials-sha256.txt').read_text().split()[0]==digest(p/'checked.dump')
result={'passed':True,'exact_canonical_data_match':True,'source_sha256':digest(p/'source.json'),
        'restored_sha256':digest(p/'restored.json'),'dump_sha256':digest(p/'checked.dump'),
        'dump_mode':'0600','unprivileged_read_denied':True,'unprivileged_modify_denied':True,
        'unprivileged_delete_denied':True,'permission_test_backend':'native Linux Docker volume',
        'rows':{k:len(v) for k,v in source.items()}}
(out/'result.json').write_text(json.dumps(result,indent=2)+'\n')
print(json.dumps(result))
PY
python3 scripts/evidence-metadata.py "$out"
