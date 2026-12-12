#!/usr/bin/env python3
"""Observe test-container state without exposing container environment secrets."""
import datetime,json,os,subprocess,sys
from pathlib import Path

def observe():
    project=os.environ.get('COMPOSE_PROJECT_NAME','gymshinary-ek3')
    def containers(*filters):
        cmd=['docker','ps','--all','--quiet']
        for value in filters:cmd+=['--filter',value]
        ids=subprocess.check_output(cmd,text=True).split()
        return [{'id':cid,'status':subprocess.check_output(
            ['docker','inspect','--format','{{.State.Status}}',cid],text=True).strip()} for cid in ids]
    zap=containers('name=^/'+project+'-zap$')
    verification=containers('label=com.docker.compose.project='+project,'label=com.docker.compose.service=verification')
    passed=not zap and all(c['status'] in ['exited','dead'] for c in verification)
    return {'passed':passed,'project':project,'utc':datetime.datetime.now(datetime.timezone.utc).isoformat(),
            'zap_removed':not zap,'zap':zap,'verification':verification,
            'verification_stopped':all(c['status'] in ['exited','dead'] for c in verification)}

if __name__=='__main__':
    result=observe()
    if len(sys.argv)>1:Path(sys.argv[1]).write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result))
    sys.exit(0 if result['passed'] else 1)
