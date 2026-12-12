#!/usr/bin/env python3
"""Bind real local reports to source fingerprints, without reading environment secrets."""
import datetime, hashlib, json, platform, subprocess, sys
from pathlib import Path
root = Path(__file__).resolve().parents[1]
output = root / sys.argv[1]
output.mkdir(parents=True, exist_ok=True)
def git(*args):
    return subprocess.check_output(['git', *args], cwd=root).decode().strip()
def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()
sources = {str(p.relative_to(root)): sha(p) for base in ['src', 'tests', 'tools']
           for p in (root / base).rglob('*') if p.is_file()
           and p.suffix in ['.cs', '.csproj'] and not {'bin', 'obj'}.intersection(p.parts)}
reports = {str(p.relative_to(output)): sha(p) for p in output.rglob('*')
           if p.is_file() and p.name != 'metadata.json'}
build = {str(p.relative_to(root)): sha(p) for p in [root/'Dockerfile', root/'global.json', root/'compose.yaml', *sorted((root/'scripts').glob('*'))]
         if p.is_file()}
data = {'checked_commit': git('rev-parse', 'HEAD'), 'utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
        'working_tree_dirty': bool(git('status', '--porcelain')), 'host': platform.platform(),
        'source_sha256': sources, 'source_fingerprint': hashlib.sha256(json.dumps(sources, sort_keys=True).encode()).hexdigest(),
        'build_sha256': build, 'reports_sha256': reports}
(output / 'metadata.json').write_text(json.dumps(data, indent=2) + '\n')
print(json.dumps({'commit': data['checked_commit'], 'source_fingerprint': data['source_fingerprint'], 'reports': len(reports)}))
