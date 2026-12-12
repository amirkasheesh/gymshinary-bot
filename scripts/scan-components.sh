#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
out="${EVIDENCE_DIR:-evidence/raw/s11}"
mkdir -p "$out" .local
docker build --pull -t gymshinary:local . > "$out/build.log" 2>&1
docker image inspect gymshinary:local --format '{{.Id}}' > "$out/checked-image-id.txt"
docker save gymshinary:local -o .local/checked-image.tar
docker run --rm -v "$PWD:/work" -w /work -e DOTNET_CLI_HOME=/tmp -e NUGET_PACKAGES=/work/.nuget/packages \
  mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd sh -c 'dotnet restore gymshinary-bot.sln >&2 && dotnet list gymshinary-bot.sln package --vulnerable --include-transitive --format json --no-restore' \
  > "$out/nuget-vulnerabilities.json" 2> "$out/nuget.log"
docker run --rm -v "$PWD/.local:/cache" -v "$PWD/$out:/out" aquasec/trivy:0.77.0@sha256:6c905f47039ccead7e05e9c452b9a880e02d5a410d7eb6b70fa71fd9f7f54a36 \
  --cache-dir /cache/trivy image --input /cache/checked-image.tar --scanners vuln --format json \
  --output /out/image.json --timeout 15m --no-progress > "$out/trivy.log" 2>&1
docker run --rm -v "$PWD/.local:/cache" -v "$PWD/$out:/out" aquasec/trivy:0.77.0@sha256:6c905f47039ccead7e05e9c452b9a880e02d5a410d7eb6b70fa71fd9f7f54a36 \
  --cache-dir /cache/trivy image --input /cache/checked-image.tar --format cyclonedx \
  --output /out/sbom.cdx.json --timeout 15m --no-progress > "$out/sbom.log" 2>&1
python3 - "$out" <<'PY'
import collections,json,sys
from pathlib import Path
p=Path(sys.argv[1]); image=json.loads((p/'image.json').read_text())
vs=[v for r in image.get('Results',[]) for v in r.get('Vulnerabilities',[])]
sca=json.loads((p/'nuget-vulnerabilities.json').read_text())
assert not sca.get('problems'),sca.get('problems')
nv=[v for project in sca['projects'] for framework in project.get('frameworks',[])
    for kind in ['topLevelPackages','transitivePackages'] for v in framework.get(kind,[]) if v.get('vulnerabilities')]
sbom=json.loads((p/'sbom.cdx.json').read_text())
assert sbom['bomFormat']=='CycloneDX' and sbom.get('components')
summary={'image_id':(p/'checked-image-id.txt').read_text().strip(),
         'image_vulnerabilities':dict(collections.Counter(v['Severity'] for v in vs)),
         'vulnerability_entries':len(vs),'unique_cves':len({v['VulnerabilityID'] for v in vs}),
         'affected_packages':len({v['PkgName'] for v in vs}),
         'nuget_vulnerable_packages':len(nv),'sbom_components':len(sbom['components']),
         'blocking_high_critical':[{'id':v['VulnerabilityID'],'package':v['PkgName'],'version':v['InstalledVersion'],'fixed':v.get('FixedVersion')}
                                   for v in vs if v['Severity'] in ['HIGH','CRITICAL']]}
(p/'summary.json').write_text(json.dumps(summary,indent=2)+'\n')
print(json.dumps(summary))
PY
python3 scripts/evidence-metadata.py "$out"
python3 - "$out" <<'PY'
import json,sys
from pathlib import Path
p=Path(sys.argv[1]); s=json.loads((p/'summary.json').read_text())
gate={'passed':not s['blocking_high_critical'] and s['nuget_vulnerable_packages']==0,
      'remaining_findings_require_review':sum(s['image_vulnerabilities'].values())}
(p/'component-gate.json').write_text(json.dumps(gate,indent=2)+'\n')
print(json.dumps(gate))
sys.exit(0 if gate['passed'] else 1)
PY
