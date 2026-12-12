#!/usr/bin/env python3
"""Send bounded synthetic requests through ZAP to isolated Gymshinary containers."""
import json,os,re,sys,time,urllib.error,urllib.parse,urllib.request,uuid
from pathlib import Path
out=Path(sys.argv[1]); out.mkdir(parents=True,exist_ok=True)
api_base='http://127.0.0.1:18092'
proxy=urllib.request.build_opener(urllib.request.ProxyHandler({'http':api_base}))
direct=urllib.request.build_opener(urllib.request.ProxyHandler({}))
observations=[]
def zap(path,**params):
    url=api_base+'/JSON/'+path+'/?'+urllib.parse.urlencode(params)
    with direct.open(urllib.request.Request(url,headers={'Host':'zap'}),timeout=10) as r: return json.load(r)
for _ in range(90):
    try:
        version=zap('core/view/version')['version']; break
    except Exception: time.sleep(1)
else: raise RuntimeError('ZAP did not become ready')
def request(name,path,expected,actor=None,text=None,extra=None):
    assert urllib.parse.urlparse(path).hostname in ['app','verification']
    headers={}; data=None
    if actor: headers['Authorization']='Bearer '+os.environ['GYMSHINARY_DAST_'+actor]
    if text is not None:
        body={'text':text}; body.update(extra or {})
        data=json.dumps(body).encode();headers['Content-Type']='application/json'
    req=urllib.request.Request(path,headers=headers,data=data)
    try:
        with proxy.open(req,timeout=15) as r: status=r.status; payload=r.read().decode(); response_headers=dict(r.headers)
    except urllib.error.HTTPError as e: status=e.code;payload=e.read().decode();response_headers=dict(e.headers)
    observations.append({'name':name,'url':path,'actor':actor or 'anonymous','expected':expected,'status':status,'body':payload,'headers':response_headers})
    (out/'http-observations.json').write_text(json.dumps(observations,ensure_ascii=False,indent=2)+'\n')
    assert status==expected,(name,status,payload)
    return payload
def collect(label):
    for _ in range(60):
        if int(zap('pscan/view/recordsToScan')['recordsToScan'])==0: break
        time.sleep(1)
    else: raise RuntimeError('Passive scan queue did not drain')
    alerts=zap('core/view/alerts',baseurl='',start=0,count=10000)
    urls=zap('core/view/urls')
    assert all(urllib.parse.urlparse(url).hostname in ['app','verification'] for url in urls['urls']),urls
    (out/f'zap-{label}.json').write_text(json.dumps(alerts,indent=2)+'\n')
    (out/f'urls-{label}.json').write_text(json.dumps(urls,indent=2)+'\n')
request('production-health','http://app:8080/health',200)
request('production-no-update-endpoint','http://app:8080/telegram/update',404,text='not-an-update')
request('production-no-command-endpoint','http://app:8080/command',404,text='/programs')
request('anonymous-command-rejected','http://verification:8080/command',401,text='/programs')
collect('anonymous')
zap('core/action/newSession',name='',overwrite='true')
endpoint='http://verification:8080/command'
def cmd(name,actor,text,expected=200,extra=None):
    value=request(name,endpoint,expected,actor,text,extra)
    try: return json.loads(value).get('response',value)
    except ValueError: return value
def ids(text): return re.findall(r'[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}',text)
def sets(text):
    return re.findall(r'^(\d+): (\d+(?:\.\d+)?) кг × (\d+)\s*$',text,re.MULTILINE)
private='DAST_PRIVATE_'+uuid.uuid4().hex[:8]
exercise='DAST Press '+uuid.uuid4().hex[:8]
program=ids(cmd('owner-create','A','/program '+private))[0]
assert private not in cmd('other-owner-list','B','/programs',extra={'actorId':1001})
cmd('other-owner-write-rejected','B',f'/rename_program {program} | Changed',404)
cmd('cross-owner-parent-rejected','B',f'/template {program} | Foreign',404)
template=ids(cmd('owner-template','A',f'/template {program} | DAST Day'))[0]
cmd('owner-exercise','A',f'/exercise {template} | {exercise} | 3 | 5 | 8')
session,snapshot=ids(cmd('owner-begin','A',f'/begin {template}'))[:2]
cmd('other-owner-set-rejected','B',f'/set {session} | {snapshot} | 6 | 80',404)
cmd('nonoperator-status-rejected','B',f'/status {session}',404)
cmd('nonoperator-interrupt-rejected','B',f'/interrupt {session} | test',404)
technical=cmd('operator-technical-status','OPERATOR',f'/status {session}')
assert exercise not in technical and private not in technical
assert '80 кг × 10' in cmd('owner-record','A',f'/set {session} | {snapshot} | 10 | 80')
assert '80 кг × 6' in cmd('owner-reuse-weight','A',f'/set {session} | {snapshot} | 6')
cmd('operator-empty-reason-rejected','OPERATOR',f'/interrupt {session} |  ',400)
cmd('operator-interrupt','OPERATOR',f'/interrupt {session} | synthetic diagnostic reason')
cmd('closed-write-rejected','A',f'/set {session} | {snapshot} | 6 | 90',409)
cmd('closed-reinterrupt-rejected','OPERATOR',f'/interrupt {session} | retry',409)
current=cmd('owner-session-read','A',f'/session {session}')
assert session in current and sets(current)==[('1','80','10'),('2','80','6')]
assert sets(cmd('owner-history','A','/history '+exercise))==[('1','80','10'),('2','80','6')]
assert cmd('other-owner-history','B','/history '+exercise)=='История упражнения пуста.'
literal="O'Brien'; DROP TABLE gym_programs; --"
cmd('literal-sql-input','A','/program '+literal)
assert literal in cmd('owner-literal-read','A','/programs')
assert private in cmd('state-preserved-after-denial','A','/programs')
# Counterexample: old history can satisfy a substring predicate for a new session.
oracle_exercise='ORACLE '+uuid.uuid4().hex[:8]
oracle_template=ids(cmd('oracle-template','A',f'/template {program} | Oracle'))[0]
cmd('oracle-exercise','A',f'/exercise {oracle_template} | {oracle_exercise} | 1 | 5 | 10')
old_session,old_snapshot=ids(cmd('oracle-old-begin','A',f'/begin {oracle_template}'))[:2]
cmd('oracle-old-80','A',f'/set {old_session} | {old_snapshot} | 10 | 80')
cmd('oracle-old-finish','A',f'/finish {old_session}')
new_session,new_snapshot=ids(cmd('oracle-new-begin','A',f'/begin {oracle_template}'))[:2]
cmd('oracle-new-65','A',f'/set {new_session} | {new_snapshot} | 10 | 65')
cmd('oracle-new-finish','A',f'/finish {new_session}')
oracle_history=cmd('oracle-history','A','/history '+oracle_exercise)
oracle_current=cmd('oracle-current-session','A',f'/session {new_session}')
assert new_session in oracle_current
oracle={'legacy_predicate_passed':'80' in oracle_history,
        'current_session_matches_80':sets(oracle_current)==[('1','80','10')],
        'current_session_matches_65':sets(oracle_current)==[('1','65','10')],
        'old_session':old_session,'current_session':new_session,
        'current_sets':sets(oracle_current),'history_contains_old_80':('1','80','10') in sets(oracle_history)}
assert oracle['legacy_predicate_passed'] and oracle['history_contains_old_80']
assert not oracle['current_session_matches_80'] and oracle['current_session_matches_65']
(out/'history-oracle.json').write_text(json.dumps(oracle,indent=2)+'\n')
collect('authenticated')
(out/'http-observations.json').write_text(json.dumps(observations,ensure_ascii=False,indent=2)+'\n')
summary={'zap_version':version,'requests':len(observations),'passed':True,
         'anonymous_alerts':len(json.loads((out/'zap-anonymous.json').read_text())['alerts']),
         'authenticated_alerts':len(json.loads((out/'zap-authenticated.json').read_text())['alerts']),
         'production_nosniff':observations[0]['headers'].get('X-Content-Type-Options')}
(out/'summary.json').write_text(json.dumps(summary,indent=2)+'\n')
print(json.dumps(summary))
