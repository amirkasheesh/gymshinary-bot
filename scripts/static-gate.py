#!/usr/bin/env python3
import hashlib,json,sys
from pathlib import Path
root=Path(__file__).resolve().parents[1]
out=Path(sys.argv[1]) if len(sys.argv)>1 else root/'evidence/raw/s09'
accepted=json.loads((root/'security/accepted-signals.json').read_text())
report=json.loads((out/'semgrep.json').read_text())
unknown=[]
for found in report['results']:
    path=found['path']; digest=hashlib.sha256((root/path).read_bytes()).hexdigest()
    key=(found['check_id'],path,found['start']['line'],digest)
    if not any((v['rule'],v['path'],v['line'],v['source_sha256'])==key for v in accepted):
        unknown.append({'rule':key[0],'path':path,'line':key[2]})
tree=json.loads((out/'gitleaks-tree.json').read_text())
history=json.loads((out/'gitleaks-history.json').read_text())
result={'passed':not (unknown or tree or history or report.get('errors')),
        'unreviewed_semgrep':unknown,'secret_tree_count':len(tree),'secret_history_count':len(history)}
(out/'triage-gate.json').write_text(json.dumps(result,indent=2)+'\n')
print(json.dumps(result))
sys.exit(0 if result['passed'] else 1)
