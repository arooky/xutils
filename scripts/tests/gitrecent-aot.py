"""使用指定发布产物验收真实临时Git与受控进程边界，保存逐调用原始字节。"""
import argparse
import collections
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

parser=argparse.ArgumentParser()
parser.add_argument('--executable',required=True)
parser.add_argument('--run-directory',required=True)
a=parser.parse_args()
exe=Path(a.executable).resolve()
run=Path(a.run_directory).resolve()
run.mkdir(exist_ok=False)
root=Path(__file__).resolve().parents[2]
sha=subprocess.check_output(['git','-C',str(root),'rev-parse','HEAD'],text=True).strip()
version=ET.parse(root/'xutils-dotnet/src/Gitrecent/Gitrecent.csproj').findtext('.//Version')
rid='win-x64' if os.name=='nt' else 'linux-x64'
records=[]
fixture=run/'fixtures'
fixture.mkdir()
empty=fixture/'empty-config';empty.write_text('',encoding='utf-8')
home=fixture/'home';home.mkdir()
template=fixture/'template';template.mkdir()
env={k:v for k,v in os.environ.items() if not k.startswith('GIT_')}
env.update(GIT_CONFIG_GLOBAL=str(empty),GIT_CONFIG_SYSTEM=str(empty),GIT_CONFIG_NOSYSTEM='1',HOME=str(home),XDG_CONFIG_HOME=str(home),GIT_TEMPLATE_DIR=str(template),GIT_TERMINAL_PROMPT='0',GIT_OPTIONAL_LOCKS='0',GCM_INTERACTIVE='Never',LC_ALL='C',NO_COLOR='1')
git=shutil.which('git');assert git

def save():
    (run/'summary.json').write_text(json.dumps(dict(sha=sha,platform=rid,binary=str(exe),binarySha256=hashlib.sha256(exe.read_bytes()).hexdigest(),version=version,cases=records),ensure_ascii=False,indent=2),encoding='utf-8')

def call(name,args,expected=0,cwd=None,program=None,extra=None,seconds=45,preparation=False):
    program=str(program or exe);cwd=Path(cwd or repo)
    child_env=env.copy();child_env.update(extra or {})
    row=dict(name=name,sha=sha,platform=rid,cwd=str(cwd),program=program,argv=list(args),expectedExit=expected,preparation=preparation,passed=False,shell=sys.version,user=os.environ.get('USERNAME',os.environ.get('USER')),environmentOverrides=extra or {})
    records.append(row)
    start=time.monotonic()
    try:
        p=subprocess.run([program,*args],cwd=cwd,env=child_env,input=b'',stdout=subprocess.PIPE,stderr=subprocess.PIPE,timeout=seconds)
        row.update(exitCode=p.returncode,elapsedMs=(time.monotonic()-start)*1000,timedOut=False)
        for stream,data in [('stdout',p.stdout),('stderr',p.stderr)]:
            (run/(name+'.'+stream)).write_bytes(data);row[stream+'Sha256']=hashlib.sha256(data).hexdigest()
        assert p.returncode==expected,(name,p.returncode,expected,p.stderr[:500],p.stdout[:500])
        if not preparation:
            assert not p.stdout.startswith(b'\xef\xbb\xbf') and not p.stderr.startswith(b'\xef\xbb\xbf'),name
        out=p.stdout.decode('utf-8','strict').replace('\r\n','\n');err=p.stderr.decode('utf-8','strict').replace('\r\n','\n')
        row['passed']=True
        return out,err
    except Exception as e:
        row['failure']=str(e);raise
    finally:
        save()

def assertion_failure(kind,value,traceback):
    if records:
        records[-1]['passed']=False
        records[-1]['failure']=repr(value)
        save()
    sys.__excepthook__(kind,value,traceback)
sys.excepthook=assertion_failure

def g(*args,cwd=None,extra=None):
    return call('prepare-%04d'%len(records),list(args),cwd=cwd,program=git,extra=extra,preparation=True)[0].strip()

def query(name,*args,cwd=None,expected=0,error=None,extra=None,seconds=45):
    out,err=call(name,list(args),cwd=cwd,expected=expected,extra=extra,seconds=seconds)
    assert err=='',(name,err)
    assert '\x1b' not in out
    j=json.loads(out)
    assert set(j)=={'tool','version','command','ok','result','error'}
    assert (j['tool'],j['version'],j['command'])==('gitrecent',version,'gitrecent')
    if error:
        assert j['ok'] is False and j['result'] is None and j['error']['code']==error,(name,j)
        return j
    assert j['ok'] is True and j['error'] is None,(name,j)
    v=j['result'];cs=v['commits']
    assert v['commit_count']==len(cs) and v['author_count']==len(v['authors']) and v['file_count']==len(v['files'])
    authors=collections.Counter((c['author_name'],c['author_email']) for c in cs)
    files=collections.Counter(p for c in cs for p in set(c['files']))
    assert {(x['name'],x['email']):x['commits'] for x in v['authors']}==authors
    assert {x['path']:x['commits'] for x in v['files']}==files
    if 'heatmap' in v:
        counts=collections.Counter(c['committed_at'].split('T')[0] for c in cs)
        assert v['heatmap']==[dict(date=d,commits=counts[d]) for d in sorted(counts)]
    if v['group']=='directory':
        groups={}
        for c in cs:
            seen=set()
            for f in c['files']:
                parts=re.split(r'[/\\]',f,maxsplit=1);key=parts[0] if len(parts)>1 else '_'
                groups.setdefault(key,[set(),0])[0].add(f);seen.add(key)
            for key in seen:groups[key][1]+=1
        expected_groups=[dict(name=k,files=len(fs),commits=n) for k,(fs,n) in groups.items()]
        expected_groups.sort(key=lambda x:(-x['commits'],-x['files'],x['name']))
        assert v['groups']==expected_groups
    return v

def commit(paths,subject,date='2026-01-01T23:30:00-05:00',author='中文作者'):
    for path,content in paths.items():
        p=repo/path;p.parent.mkdir(parents=True,exist_ok=True);p.write_text(content,encoding='utf-8')
    g('add','--all')
    g('-c','user.name='+author,'-c','user.email='+('a' if author=='中文作者' else 'b')+'@example.invalid','-c','commit.gpgsign=false','-c','core.hooksPath='+str(template),'commit','--allow-empty','-m',subject,extra={'GIT_AUTHOR_DATE':date,'GIT_COMMITTER_DATE':'2026-02-01T12:00:00Z'})
    return g('rev-parse','HEAD')

repo=fixture/'中文-🚀';repo.mkdir()
g('init','-b','master','--template='+str(template))
base=commit({'README.md':'base\n','src/根.cs':'a\n','docs/a.MD':'文\n'},'根\x1f主题')
g('branch','base')
known=[base]
for i in range(12):
    known.append(commit({('src/a.cs' if i%2==0 else 'docs/a.MD'):str(i)},'主题-%02d'%i,'2026-01-02T00:30:00+09:00' if i%2 else '2026-01-01T23:30:00-05:00','中文作者' if i%2 else 'Second'))
empty_oid=commit({},'空提交')
g('branch','topic')
g('-c','user.name=验收','-c','user.email=test@example.invalid','-c','tag.gpgsign=false','tag','-a','tagged','-m','附注',known[-1])

v=query('default','--json')
assert v['limit']==10 and v['commit_count']==10 and not {'range','extensions','heatmap'}&v.keys()
v=query('range-full','--json','--range','base..topic','--heatmap','--group','directory')
assert v['limit'] is None and v['commit_count']==13 and not v['range']['truncated']
assert {c['sha'] for c in v['commits']}==set(known[1:]+[empty_oid])
assert (v['range']['from_sha'],v['range']['to_sha'])==(base,empty_oid)
for n,truncated in [(1,True),(13,False),(14,False)]:
    v=query('range-limit-'+str(n),'--json','--range','base..topic','--limit',str(n))
    assert v['commit_count']==min(n,13) and v['range']['truncated']==truncated
v=query('range-filter-after-limit','--json','--range','base..topic','--limit','1','--extensions','cs','--heatmap','--group','directory')
assert v['commit_count']==0 and v['range']['truncated'] and v['heatmap']==[] and v['groups']==[]
v=query('extensions-no-backfill','--json','--limit','1','--extensions','cs')
assert v['commit_count']==0
v=query('extensions-normalize','--json','--extensions',' CS,.md,cs ','--heatmap','--group','directory','--limit','1000')
assert v['extensions']==['.cs','.md'] and v['commit_count']==13
v=query('same-range','--json','--range','base..base');assert v['commit_count']==0
v=query('reverse-range','--json','--range','topic..base');assert v['commit_count']==0
v=query('annotated-tag','--json','--range','base..tagged');assert v['range']['to_sha']==known[-1] and v['commit_count']==12
v=query('author','--json','--author','Second','--limit','1000');assert v['commit_count']==6 and all(c['author_name']=='Second' for c in v['commits'])
v=query('pathspec','--json',str(repo),'--','src/');assert v['paths']==['src/'] and all(all(p.startswith('src/') for p in c['files']) for c in v['commits'])
v=query('range-path-author','--json','--range','base..topic','--author','Second',str(repo),'--',':(glob)src/*.cs');assert v['commit_count']==6
v=query('since-old','--json','--since','2025-01-01','--limit','1000');assert v['commit_count']==14
v=query('since-git-approxidate','--json','--since','2100-01-01');assert [c['sha'] for c in v['commits']]==g('log','-n','10','--since=2100-01-01','--format=%H').splitlines()
v=query('since-future','--json','--since','2030-01-01');assert v['commit_count']==0
v=query('days','--json','--days','36500');assert v['days']==36500
v=query('heatmap-offset','--json','--heatmap','--limit','1000');assert v['heatmap']==[{'date':'2026-01-01','commits':8},{'date':'2026-01-02','commits':6}]
for path in ['中文文件.md','-leading.md']+(['中文\t名.md','quote"file.md','back\\slash.md','换\n行.md'] if os.name!='nt' else []):
    commit({path:'字\n'},'特殊路径')
    v=query('unicode-path-'+str(len(records)),'--json','--limit','1','--extensions','md');assert v['commits'][0]['files']==[path]
for patharg in [str(repo),str(repo).replace('\\','/')]:
    v=query('repo-separators-'+str(len(records)),'--json',patharg);assert Path(v['repo']).resolve()==repo
out,err=call('human',['--no-color','--limit','1']);assert not err and '特殊路径' in out
out,err=call('verbose',['-vv','--no-color','--limit','1']);assert not err and '中文作者 <a@example.invalid>' in out and '中文' in out
v=query('quiet-json','-q','--json','--heatmap','--group','directory');assert 'heatmap' in v
out,err=call('quiet',['-q','--heatmap','--group','directory']);assert not err and out==''.join(str(f['commits'])+'\t'+f['path']+'\n' for f in v['files'])
out,err=call('no-color',['--limit','1'],extra={'NO_COLOR':'1'});assert not err and '\x1b' not in out

# 九条帮助示例均原参数在同一真实临时仓库运行。
help_out,err=call('help',['--help']);assert not err and '示例' in help_out and 'gitrecent --man' in help_out
# v0.7既定短帮助将完整退出码表放到手册；在真实对应入口保留原124断言。
man_out,err=call('manual',['--man']);assert not err and '.SH EXIT STATUS' in man_out and '124' in man_out
examples=[[],['--days','7','--json'],['--since','2 weeks ago','--json'],['--first-parent'],['--','README.md'],['--group','directory','--limit','5'],['--extensions','cs,md'],['--heatmap','--json'],['--range','base..topic','--json']]
for i,args in enumerate(examples):
    out,err=call('help-example-'+str(i+1),args);assert not err
    if '--json' in args:assert json.loads(out)['ok']
    else:assert 'commits' in out

for name,args,code,exitcode in [
    ('limit0',['--limit','0'],'invalid_limit',3),('limit1001',['--limit','1001'],'invalid_limit',3),('days0',['--days','0'],'invalid_days',3),('days36501',['--days','36501'],'invalid_days',3),('sinceblank',['--since',' '],'invalid_since',3),('both-time',['--days','1','--since','yesterday'],'usage',2),('bad-group',['--group','heatmap'],'invalid_group',3),('bad-extension',['--extensions','*.cs'],'invalid_extensions',3),('empty-extension',['--extensions','cs,,md'],'invalid_extensions',3),('bad-range',['--range','base...topic'],'invalid_range',3),('open-range',['--range','..topic'],'invalid_range',3),('duplicate-range',['--range','base..topic','--range','base..topic'],'invalid_range',3),('unknown-endpoint',['--range','base..missing'],'invalid_range',3),('injection-endpoint',['--range','base..--output=/bad'],'invalid_range',3),('tree-endpoint',['--range','base..HEAD^{tree}'],'invalid_range',3)]:
    query('error-'+name,'--json',*args,expected=exitcode,error=code)
missing=fixture/'不存在-🚀'
query('missing-json','--json',str(missing),expected=4,error='not_found')
out,err=call('missing-human',['--no-color',str(missing)],expected=4)
assert out=='' and str(missing).replace('\\', '\\\\') in err
# 允许将验收报告放在工作树内。非仓库夹具不能向上发现宿主仓库。
query('not-repo','--json',str(home),expected=4,error='not_a_repo',
      extra={'GIT_CEILING_DIRECTORIES':str(fixture)})
query('not-directory','--json',str(empty),expected=3,error='not_a_directory')
call('usage-missing-value',['--limit'],expected=2)
query('git-missing','--json',extra={'PATH':str(home)},expected=4,error='git_not_found')
unborn=fixture/'unborn';unborn.mkdir();g('init','-b','master','--template='+str(template),cwd=unborn)
v=query('unborn','--json','--heatmap','--group','directory',cwd=unborn);assert v['head'] is None and v['commit_count']==0 and v['heatmap']==[]
(unborn/'.git/refs/heads/broken').write_text('not-an-object\n',encoding='ascii')
query('corrupt-ref','--json',cwd=unborn,expected=1,error='git_failed')

# 合并及分叉差集采用真实Git，不要求range起点是祖先。
g('checkout','-b','side','base');side=commit({'side.txt':'s'},'旁支')
g('checkout','master');g('-c','user.name=Merge','-c','user.email=merge@example.invalid','-c','commit.gpgsign=false','-c','core.hooksPath='+str(template),'merge','--no-ff','-m','合并','side')
v=query('first-parent','--json','--range','base..master','--first-parent');assert side not in {c['sha'] for c in v['commits']}
v=query('all-parents','--json','--range','base..master');assert side in {c['sha'] for c in v['commits']}
v=query('diverged','--json','--range','topic..side');assert [c['sha'] for c in v['commits']]==[side]
if os.name!='nt':
    protected=fixture/'permission';protected.mkdir();protected.chmod(0)
    try:query('permission','--json',str(protected),expected=5,error='permission_denied')
    finally:protected.chmod(0o700)

# 实际SHA-256仓库验证64位OID，并保留blob端点拒绝负例。
original_repo=repo
repo=fixture/'sha256';repo.mkdir()
g('init','-b','master','--object-format=sha256','--template='+str(template))
first=commit({'README.md':'sha256'},'sha256起点')
g('branch','base')
second=commit({'two.txt':'two'},'sha256终点')
v=query('sha256-range','--json','--range','base..HEAD')
assert len(first)==64 and v['range']['from_sha']==first and v['range']['to_sha']==second and v['commit_count']==1
blob=g('rev-parse','HEAD:README.md')
query('blob-endpoint','--json','--range','base..'+blob,expected=3,error='invalid_range')
repo=original_repo

# 受控helper保留默认100000/64MiB/30秒，不缩小产品阈值。
helper=fixture/'helper';helper.mkdir()
(helper/'Program.cs').write_bytes((root/'scripts/tests/gitrecent-boundary-helper.cs').read_bytes())
(helper/'helper.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><AssemblyName>git</AssemblyName><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>',encoding='utf-8')
dotnet=shutil.which('dotnet');assert dotnet
call('helper-build',['publish','helper.csproj','-c','Release','-o','out','-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:UseSharedCompilation=false'],cwd=helper,program=dotnet,preparation=True,seconds=180)
trace=run/'helper-trace.txt'
helper_env={'PATH':str(helper/'out')+os.pathsep+os.environ.get('PATH',''),'GITRECENT_BOUNDARY_TRACE':str(trace),'GITRECENT_BOUNDARY_MODE':'protocol'}
v=query('boundary-protocol','--json','--range','base..topic','--since','2 weeks ago','--author','Ada Lovelace',str(repo),'--','my file.txt',extra=helper_env)
rows=[line.split('\x1e') for line in trace.read_text(encoding='utf-8').strip('\n').split('\n')]
assert all(row[:3]==['0','0','Never'] for row in rows)
logs=[row[3:] for row in rows if 'log' in row[3:]];assert len(logs)==1
log=logs[0];assert 'base..topic' not in log and log[log.index('-n')+1]=='100001'
assert log[log.index('--not')-1:log.index('--not')+2]==['a'*40,'--not','a'*40]
assert log[-2:]==['--','my file.txt'] and '--since=2 weeks ago' in log and '--author=Ada Lovelace' in log
assert len([r for r in rows if '--end-of-options' in r])==2
for n,fail in [(100000,False),(100001,True)]:
    x=helper_env|{'GITRECENT_BOUNDARY_MODE':'count-'+str(n)}
    v=query('boundary-count-'+str(n),'--json','--range','base..topic',extra=x,expected=3 if fail else 0,error='range_too_large' if fail else None,seconds=60)
    if not fail:assert v['commit_count']==100000
for delta,fail in [(-1,False),(0,False),(1,True)]:
    size=64*1024*1024+delta
    x=helper_env|{'GITRECENT_BOUNDARY_MODE':'bytes-'+str(size)}
    v=query('boundary-bytes-'+str(size),'--json','--range','base..topic',extra=x,expected=3 if fail else 0,error='range_too_large' if fail else None,seconds=60)
    if not fail:assert v['commit_count']==1
query('boundary-30s-timeout','--json','--range','base..topic',extra=helper_env|{'GITRECENT_BOUNDARY_MODE':'timeout'},expected=124,error='timeout',seconds=38)
last=records[-1];assert 29000<=last['elapsedMs']<38000
save()
print(f'{rid} 专项调用全部通过，SHA={sha}，{len(records)}项（含真实Git及helper准备）')
