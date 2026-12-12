#!/usr/bin/env python3
"""Check real outputs before allowing a release artifact to be assembled."""
import datetime,hashlib,json,re,subprocess,sys,xml.etree.ElementTree as ET
from pathlib import Path
root=Path(__file__).resolve().parents[1]
out=root/'evidence/raw/final'
head=subprocess.check_output(['git','rev-parse','HEAD'],cwd=root).decode().strip()
assert not subprocess.check_output(['git','status','--porcelain'],cwd=root).strip(), 'Commit the candidate before final verification'
read=lambda p:json.loads((out/p).read_text())
metas=[read(f'{p}/metadata.json') for p in ['s08','s09','s11','s12','backup']]
assert all(not m['working_tree_dirty'] for m in metas)
assert len({m['source_fingerprint'] for m in metas})==1
for metadata in metas:
    # A merge may change only the commit identity; do not pretend tests ran on that SHA.
    for path, digest in {**metadata['source_sha256'], **metadata['build_sha256']}.items():
        assert hashlib.sha256((root/path).read_bytes()).hexdigest()==digest, path
candidate=json.loads((root/'documents/EK3_CANDIDATE.json').read_text())
assert metas[0]['source_fingerprint']==candidate['application_source_fingerprint']
trx=list((out/'s08/tests').glob('*.trx'));assert len(trx)==1,trx
counters=ET.parse(trx[0]).getroot().find('.//{*}Counters').attrib
assert int(counters['total'])==21 and int(counters['failed'])==0 and int(counters['notExecuted'])==0,counters
static=read('s09/triage-gate.json');assert static['passed']
components=read('s11/summary.json');assert not components['blocking_high_critical'] and components['nuget_vulnerable_packages']==0
dast=read('s12/summary.json');assert dast['passed'] and dast['requests']==26 and dast['production_nosniff']=='nosniff'
assert dast['anonymous_alerts']==0 and dast['authenticated_alerts']==0,dast
backup=read('backup/result.json');assert backup['passed'] and backup['exact_canonical_data_match'] and backup['unprivileged_read_denied']
image_id=(out/'s11/checked-image-id.txt').read_text().strip()
assert image_id==(out/'s12/production-image-id.txt').read_text().strip(),'DAST must run the same production image that was scanned'
cid=subprocess.check_output(['docker','compose','ps','-q','app'],cwd=root).decode().strip()
container=json.loads(subprocess.check_output(['docker','inspect',cid]))[0]
hardening={'user':container['Config']['User'],'read_only':container['HostConfig']['ReadonlyRootfs'],
           'cap_drop':container['HostConfig']['CapDrop'],'security_opt':container['HostConfig']['SecurityOpt'],
           'ports':container['HostConfig']['PortBindings'],
           'docker_socket_mounted':any('docker.sock' in m.get('Destination','') for m in container['Mounts'])}
assert hardening['user'] not in ['', '0','root'] and hardening['read_only'] and 'ALL' in hardening['cap_drop']
assert any('no-new-privileges' in s for s in hardening['security_opt']) and not hardening['docker_socket_mounted']
assert all(b['HostIp']=='127.0.0.1' for bindings in hardening['ports'].values() for b in bindings)
image=json.loads(subprocess.check_output(['docker','image','inspect','gymshinary:local']))[0]
platform=image['Os']+'/'+image['Architecture']
assert platform==candidate['platform'],platform
# Verify all repository-relative documentation targets are actually committed, not only present locally.
for path in [root/'README.md',*root.glob('documents/**/*.md')]:
    for link in re.findall(r'\]\(([^)]+)\)',path.read_text()):
        if link.startswith(('https://','http://','#')):continue
        target=link.split('#')[0]
        if not target:continue
        resolved=(path.parent/target).resolve();assert resolved.exists(),(path,link)
        rel=resolved.relative_to(root)
        subprocess.check_call(['git','ls-files','--error-unmatch',str(rel)],cwd=root,stdout=subprocess.DEVNULL)
report={'passed':True,'commit':head,'candidate_ref':candidate['candidate_ref'],
        'execution_commits':sorted({m['checked_commit'] for m in metas}),'source_equivalence_checked':True,
        'utc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'platform':platform,
        'source_fingerprint':metas[0]['source_fingerprint'],'production_image_id':image_id,
        'dockerfile_sha256':hashlib.sha256((root/'Dockerfile').read_bytes()).hexdigest(),
        'tests':{k:int(v) for k,v in counters.items()},'static':static,'components':components,
        'dast':dast,'backup':backup,'hardening':hardening,
        'scope':'isolated synthetic-data environment only; see Release Decision'}
(out/'verification.json').write_text(json.dumps(report,indent=2)+'\n')
print(json.dumps({'passed':True,'commit':head,'image':image_id,'tests':21,'dast_requests':26,'platform':platform}))
