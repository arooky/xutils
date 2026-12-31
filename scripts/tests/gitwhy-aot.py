"""使用指定发布产物验收真实临时Git与受控进程边界，保存逐调用原始字节。"""
import argparse
import collections
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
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
version=ET.parse(root/'xutils-dotnet/src/Gitwhy/Gitwhy.csproj').findtext('.//Version')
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
    return call('prepare-%04d'%len(records),['-c','i18n.logOutputEncoding=utf-8',*args],cwd=cwd,program=git,extra=extra,preparation=True)[0].strip()

def query(name,*args,cwd=None,expected=0,error=None,extra=None,seconds=45):
    out,err=call(name,['--json',*args],cwd=cwd,expected=expected,extra=extra,seconds=seconds)
    assert err=='' and '\x1b' not in out,(name,err)
    assert 'SOURCE-LINE-MUST-NOT-ECHO' not in out
    j=json.loads(out)
    assert set(j)=={'tool','version','command','ok','result','error'}
    assert (j['tool'],j['version'],j['command'])==('gitwhy',version,'gitwhy')
    if error:
        assert j['ok'] is False and j['result'] is None and j['error']['code']==error,(name,j)
        return j
    assert j['ok'] is True and j['error'] is None,(name,j)
    return j['result']

def commit(paths,subject,author='中文作者'):
    for path,content in paths.items():
        p=repo/path;p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(content.encode('utf-8'))
    g('add','--all')
    g('-c','user.name='+author,'-c','user.email=a@example.invalid','-c','commit.gpgsign=false','-c','core.hooksPath='+str(template),'commit','--allow-empty','-m',subject,extra={'GIT_AUTHOR_DATE':'2020-01-01T23:30:00-05:00','GIT_COMMITTER_DATE':'2020-01-02T12:00:00Z'})
    return g('rev-parse','HEAD')

repo=fixture/'真实 仓库-🚀';repo.mkdir()
g('init','-b','master','--template='+str(template))
first=commit({'README.md':'SOURCE-LINE-MUST-NOT-ECHO-one\nSOURCE-LINE-MUST-NOT-ECHO-two\n','dir/文件.txt':'初始\n'},'初始主题')
second=commit({'README.md':'SOURCE-LINE-MUST-NOT-ECHO-one\nSOURCE-LINE-MUST-NOT-ECHO-TWO\n'},'修改第二行','第二作者')
v=query('last','README.md');assert v['sha']==second and v['author_name']=='第二作者' and v['insertions']==1 and v['deletions']==1 and 'revision' not in v
v=query('stat','--stat','README.md');assert v['sha']==second
v=query('history','--history','2','README.md');assert [x['sha'] for x in v['commits']]==[second,first] and v['history']==2
v=query('history-default','--history','README.md');assert v['history']==10
v=query('line','--line','1','README.md');assert v['sha']==first and v['insertions'] is None
v=query('line-history','--history','2','--line','2','README.md');assert [x['sha'] for x in v['commits']]==[second,first]
v=query('range','--lines','1:2','README.md');assert v['revision']==second and [x['sha'] for x in v['lines']]==[first,second] and 'sha' not in v
v=query('revision-last','--revision',first,'README.md');assert v['sha']==first and v['revision']==first
v=query('revision-history','--revision',first,'--history','2','README.md');assert len(v['commits'])==1
v=query('revision-line-history','--revision',first,'--history','2','--line','2','README.md');assert len(v['commits'])==1 and v['sha']==first
v=query('revision-line','--revision',first,'--line','2','README.md');assert v['sha']==first
v=query('revision-range','--revision',first,'--lines','1:2','README.md');assert all(x['sha']==first for x in v['lines'])
g('-c','user.name=Tag','-c','user.email=tag@example.invalid','-c','tag.gpgsign=false','tag','-a','snapshot','-m','snapshot',first)
v=query('tag','--revision','snapshot','--line','1','README.md');assert v['revision']==first
blob=g('rev-parse','HEAD:README.md')
query('blob-revision','--revision',blob,'README.md',expected=3,error='invalid_revision')
(repo/'README.md').write_text('UNCOMMITTED-SOURCE-LINE-MUST-NOT-ECHO\nchanged\n',encoding='utf-8')
query('uncommitted','--line','1','README.md',expected=4,error='no_history')
v=query('dirty-range','--lines','1:2','README.md');assert [x['sha'] for x in v['lines']]==[first,second]
v=query('dirty-revision-line','--revision',first,'--line','1','README.md');assert v['sha']==first
g('restore','README.md')
# 全部帮助示例原参数，等价自建README夹具。
help_out,err=call('help',['--help']);assert not err
examples=[]
for line in help_out.split('示例:',1)[1].split('退出码:',1)[0].split('\n'):
    m=re.match(r'\s+gitwhy (.+)$',line)
    if m:examples.append(m.group(1).split())
assert examples == [
    ['README.md'], ['--json', 'README.md'], ['--follow', 'README.md'],
    ['--line', '1', 'README.md'], ['--lines', '1:1', 'README.md'],
    ['--revision', 'HEAD', '--line', '1', 'README.md'], ['--line', '1', 'README.md', '--show-files'],
    ['README.md', '--show-files'], ['--history', '2', 'README.md'],
    ['--lines', '1:2', 'README.md'],
    ['--compare', 'HEAD~1', '--lines', '1:2', 'README.md'],
    ['--completion', 'bash', '>', 'gitwhy-completion.bash'], ['--man', '>', 'gitwhy.1'],
], examples
for i,args in enumerate(examples):
    if '>' in args:
        split=args.index('>');argv=args[:split];target=args[split+1]
        if os.name=='nt':
            quote=lambda value: "'"+value.replace("'","''")+"'"
            command='& '+ ' '.join(quote(value) for value in [str(exe),*argv])+' > '+quote(target)+'; exit $LASTEXITCODE'
            out,err=call('help-example-'+str(i),['-NoProfile','-NonInteractive','-Command',command],program=shutil.which('pwsh'))
        else:
            command=shlex.join([str(exe),*argv])+' > '+shlex.quote(target)
            out,err=call('help-example-'+str(i),['--noprofile','--norc','-c',command],program=shutil.which('bash'))
        artifact=(repo/target).read_bytes()
        assert not out and not err and not artifact.startswith(b'\xef\xbb\xbf')
        artifact.decode('utf-8','strict')
        assert (b'complete -o filenames' in artifact) if target.endswith('.bash') else (b'.TH GITWHY 1' in artifact)
    else:
        out,err=call('help-example-'+str(i),args);assert not err and 'SOURCE-LINE-MUST-NOT-ECHO' not in out
for name,args in [('last',[]),('history',['--history','2']),('line',['--line','2']),('lines',['--lines','1:2'])]:
    v=query('dual-'+name,*args,'README.md')
    out,err=call('human-'+name,['--no-color',*args,'README.md']);assert not err and '修改第二行' in out
    verbose,err=call('verbose-'+name,['-v',*args,'README.md']);assert not err and second in verbose and 'a@example.invalid' in verbose
    quiet,err=call('quiet-'+name,['-q','-v',*args,'README.md']);assert not err
    if name=='lines':assert quiet=='1\t'+first[:7]+'\n2\t'+second[:7]+'\n'
    elif name=='history':assert quiet==second[:7]+'\n'+first[:7]+'\n'
    else:assert quiet==second[:7]+'\n'
    assert '\x1b' not in out+verbose+quiet and 'SOURCE-LINE-MUST-NOT-ECHO' not in out+verbose+quiet
# Git配置覆盖仅对子进程生效。
g('config','i18n.logOutputEncoding','GBK');before=(repo/'.git/config').read_bytes()
v=query('git-encoding-override','README.md');assert v['subject']=='修改第二行' and v['author_name']=='第二作者'
v=query('blame-encoding-override','--lines','1:2','README.md');assert v['lines'][0]['author_name']=='中文作者'
assert before==(repo/'.git/config').read_bytes()
# 真实路径/rename/快照与磁盘分离。
old=commit({'old.txt':'SOURCE-LINE-MUST-NOT-ECHO-rename\n'},'旧名')
g('mv','old.txt','renamed.txt');renamed=commit({},'重命名')
v=query('follow','--follow','--history','5','renamed.txt');assert v['follow'] and old in {x['sha'] for x in v['commits']}
v=query('revision-follow','--revision','HEAD','--follow','--history','5','renamed.txt');assert old in {x['sha'] for x in v['commits']}
v=query('old-name-snapshot','--revision',old,'--lines','1:1','old.txt');assert v['lines'][0]['sha']==old
(repo/'old.txt').mkdir()
v=query('file-became-directory','--revision',old,'--line','1','old.txt');assert v['sha']==old
query('current-directory','--line','1','old.txt',expected=3,error='invalid_path')
(repo/'old.txt').rmdir()
names=['空 格-🚀.txt','-dash.txt',':literal.txt','[glob].txt'] if os.name!='nt' else ['空 格-🚀.txt','-dash.txt','[glob].txt']
if os.name!='nt':names+=['back\\slash.txt','quote"file.txt','tab\tname.txt','new\nline.txt']
for i,name in enumerate(names):
    oid=commit({name:'SOURCE-LINE-MUST-NOT-ECHO-path\n'},'路径'+str(i))
    v=query('literal-'+str(i),'--revision','HEAD','--lines','1:1','--',name);assert v['path']==name and v['lines'][0]['sha']==oid and v['lines'][0]['original_path']==name
    if name.startswith('-'):
        v=query('dash-default','--',name);assert v['sha']==oid
        v=query('dash-history','--history','--',name);assert v['history']==10
crlf=commit({'crlf.txt':'a\r\nb\r\n','empty.txt':''},'换行')
v=query('crlf','--lines','1:2','crlf.txt');assert len(v['lines'])==2
query('empty-range','--lines','1:1','empty.txt',expected=3,error='invalid_lines')
v=query('directory-last','dir');assert v['sha']==first
for name,args,code,exitcode in [
 ('line0',['--line','0'],'invalid_line',3),('linebad',['--line','a'],'invalid_line',3),('linepast',['--line','99'],'invalid_line',3),
 ('history0',['--history=0'],'invalid_history',3),('historynegative',['--history=-1'],'invalid_history',3),('historybad',['--history=x'],'invalid_history',3),
 ('range0',['--lines','0:1'],'invalid_lines',3),('rangereverse',['--lines','2:1'],'invalid_lines',3),('rangeoverflow',['--lines','1:10001'],'invalid_lines',3),('rangepast',['--lines','1:3'],'invalid_lines',3),
 ('rangeblank',['--lines','1: 2'],'invalid_lines',3),('rangetrim',['--lines',' 1:2 '],'invalid_lines',3),
 ('revisionbad',['--revision','absent'],'invalid_revision',3),('revisionempty',['--revision',' '],'invalid_revision',3),
 ('range-line',['--lines','1:2','--line','1'],'usage',2),('range-follow',['--lines','1:2','--follow'],'usage',2),('range-history',['--lines','1:2','--history','2'],'usage',2),('line-follow',['--line','1','--follow'],'usage',2)]:
    query('error-'+name,*args,'README.md',expected=exitcode,error=code)
query('missing','missing-中文.md',expected=4,error='no_history')
query('snapshot-missing','--lines','1:1','missing-中文.md',expected=4,error='no_history')
query('snapshot-directory','--lines','1:1','dir',expected=3,error='invalid_path')
for i,args in enumerate([[],['--line'],['--revision'],['--lines'],['-bad'],['README.md','other']]):call('usage-'+str(i),args,expected=2)
query('empty-path',' ',expected=3,error='invalid_path')
query('git-missing','README.md',extra={'PATH':str(home)},expected=4,error='git_not_found')
unborn=fixture/'unborn';unborn.mkdir();g('init','-b','master','--template='+str(template),cwd=unborn)
query('unborn','--revision','bad','file',cwd=unborn,expected=4,error='no_history')
# 即使结果目录位于工作树中，非仓库样例也不能向上发现宿主仓库。
query('not-repo',str(home),expected=4,error='not_a_repo',extra={'GIT_CEILING_DIRECTORIES':str(fixture)})
original_repo=repo
repo=fixture/'sha256';repo.mkdir();g('init','-b','master','--object-format=sha256','--template='+str(template))
a256=commit({'README.md':'SOURCE-LINE-MUST-NOT-ECHO-a\nSOURCE-LINE-MUST-NOT-ECHO-b\n'},'SHA256')
assert len(a256)==64
v=query('sha256-range','--lines','1:2','README.md');assert v['revision']==a256 and all(x['sha']==a256 for x in v['lines'])
v=query('sha256-history','--revision','HEAD','--history','2','README.md');assert v['sha']==a256
(repo/'README.md').write_text('dirty\n',encoding='utf-8');query('sha256-uncommitted','--line','1','README.md',expected=4,error='no_history')
repo=original_repo
# 实际10000行边界与超过边界的严格负例。
large=commit({'large.txt':('SOURCE-LINE-MUST-NOT-ECHO-large\n'*10000)},'一万行')
v=query('range-10000','--lines','1:10000','large.txt',seconds=60);assert len(v['lines'])==10000
query('range-10001','--lines','1:10001','large.txt',expected=3,error='invalid_lines')
# 受控helper只验证进程协议与边界，另留trace，不冒充真实Git。
helper=fixture/'helper';helper.mkdir()
(helper/'Program.cs').write_bytes((root/'scripts/tests/gitwhy-boundary-helper.cs').read_bytes())
(helper/'helper.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><AssemblyName>git</AssemblyName><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>',encoding='utf-8')
call('helper-build',['publish','helper.csproj','-c','Release','-o','out','-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:UseSharedCompilation=false'],cwd=helper,program=shutil.which('dotnet'),preparation=True,seconds=180)
# helper只在解析完成后移动自建真实仓库HEAD，其余命令委托真实Git。
move_env={'PATH':str(helper/'out')+os.pathsep+os.environ.get('PATH',''),'GITWHY_BOUNDARY_MODE':'move-head','GITWHY_REAL_GIT':git,'GITWHY_MOVE_OID':first}
v=query('real-head-moves-after-resolve','--lines','1:2','README.md',extra=move_env)
assert v['revision']==large and [x['sha'] for x in v['lines']]==[first,second]
assert g('rev-parse','HEAD')==first
g('update-ref','refs/heads/master',large)
trace=run/'helper-trace.txt'
helper_env={'PATH':str(helper/'out')+os.pathsep+os.environ.get('PATH',''),'GITWHY_BOUNDARY_TRACE':str(trace),'GITWHY_BOUNDARY_MODE':'protocol'}
v=query('boundary-protocol','--revision','HEAD','--lines','1:2','README.md',extra=helper_env);assert v['revision']=='a'*40 and v['lines'][0]['sha']=='b'*40
rows=[line.split('\x1e') for line in trace.read_text(encoding='utf-8').strip('\n').split('\n')]
assert all(row[0]=='0' for row in rows)
argv=[row[1:] for row in rows]
assert len([r for r in argv if '--end-of-options' in r])==1
blames=[r for r in argv if 'blame' in r];assert len(blames)==1
for row in argv:
    assert row[:6]==['-C',str(repo),'-c','core.quotepath=false','-c','i18n.logOutputEncoding=utf-8']
    if 'blame' in row or 'ls-tree' in row:assert 'a'*40 in row and 'HEAD' not in row and '--literal-pathspecs' in row
for delta,fail in [(-1,False),(0,False),(1,True)]:
    v=query('boundary-bytes-'+str(delta),'--lines','1:2','README.md',extra=helper_env|{'GITWHY_BOUNDARY_MODE':'bytes-'+str(64*1024*1024+delta)},expected=3 if fail else 0,error='output_limit' if fail else None,seconds=60)
for mode,error,code in [('zeros40','no_history',4),('zeros64','no_history',4),('partial','invalid_lines',3),('source-error','git_failed',1),('bad-oid','invalid_revision',3),('multi-oid','invalid_revision',3),('timeout','timeout',124)]:
    query('boundary-'+mode,'--lines','1:2','README.md',extra=helper_env|{'GITWHY_BOUNDARY_MODE':mode},expected=code,error=error,seconds=38)
    if mode=='timeout':assert 29000<=records[-1]['elapsedMs']<38000
save()
print(f'{rid} 专项调用全部通过，SHA={sha}，{len(records)}项（真实Git与helper准备分别标记）')
