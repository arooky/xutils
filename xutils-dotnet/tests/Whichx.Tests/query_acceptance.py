"""Whichx 0.7 默认入口、任务、帮助、补全和真实控制台门禁；夹具均私有，不执行候选。"""
import argparse,base64,concurrent.futures,ctypes,hashlib,json,os,shlex,shutil,subprocess,sys,time
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable');p.add_argument('--fixtures',required=True);p.add_argument('--report',required=True);p.add_argument('--pwsh',required=True);p.add_argument('--zsh');a=p.parse_args()
exe=Path(a.executable).resolve();root=Path(a.fixtures).resolve();root.mkdir(parents=True,exist_ok=False);report=Path(a.report).resolve();report.parent.mkdir(parents=True,exist_ok=True)
repo=Path(__file__).resolve().parents[3];sha=subprocess.check_output(['git','-C',str(repo),'rev-parse','HEAD'],text=True).strip();win=os.name=='nt';ext='.EXE' if win else '';sep=';' if win else ':';rows=[]
bins=[root/'中文目录',root/'第二候选'];[x.mkdir() for x in bins]
def make(directory,name):
 f=directory/(name+ext);f.write_text('候选不能执行',encoding='utf-8')
 if not win:f.chmod(0o755)
 return str(f)
files={n:make(bins[0],n) for n in ['git','path','resolve','completion','man','whichx','中文工具😀','--why','dotnet','python','wx-path-sentinel']};other=make(bins[1],'git')
env={**os.environ,'PATH':sep.join(map(str,bins)),'PATHEXT':'.EXE','NO_COLOR':'1'}
snapshot=root/'snapshot.json';snapshot.write_text(json.dumps({'path':env['PATH'],'pathext':'.EXE'},ensure_ascii=False),encoding='utf-8');shutil.copy2(snapshot,root/'terminal-a.json');(root/'tools.txt').write_text('git\n中文工具😀\n',encoding='utf-8')
def save():report.write_text(json.dumps(dict(sha=sha,dirty=bool(subprocess.check_output(['git','-C',str(repo),'status','--porcelain'])),platform='win-x64' if win else 'linux-x64',uid=None if win else os.getuid(),executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),passed=sum(x['status']=='PASS' for x in rows),failed=sum(x['status']=='FAIL' for x in rows),cases=rows),ensure_ascii=False,indent=2),encoding='utf-8')
def run(name,args,code=0,body=b'',check=lambda o,e:True,command=None,timeout=20):
 cmd=command or [str(exe),*args];row=dict(name=name,command=cmd,expected=code,status='FAIL');rows.append(row)
 try:
  r=subprocess.run(cmd,input=body,capture_output=True,cwd=root,env=env,timeout=timeout);o=r.stdout.decode('utf-8');e=r.stderr.decode('utf-8');row.update(actual=r.returncode,stdout=o,stderr=e,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode());assert r.returncode==code,(r.returncode,code,o,e);assert not r.stdout.startswith(b'\xef\xbb\xbf') and not r.stderr.startswith(b'\xef\xbb\xbf');assert check(o.replace('\r\n','\n'),e.replace('\r\n','\n')),(o,e);row['status']='PASS'
 except Exception as error:row['error']=repr(error)
 save();print(name+': '+row['status'],flush=True);return row
for args in [['git','--help'],['--all','-h']]:
 run('默认入口帮助-'+repr(args),args,check=lambda o,e:'whichx [选项] <名称>...' in o and 'Usage:\n  whichx resolve' not in o and not e)
for args in [['--env'],['git','--env'],['--env','--json'],['resolve','git','--env'],['path','--env']]:
 run('缺失快照值-'+repr(args),args,2,check=lambda o,e:not o and '--env 缺少快照文件' in e and 'Required argument' not in e and len(e.splitlines())==1)
run('显式诊断帮助',['resolve','--help'],check=lambda o,e:'whichx resolve <command>' in o and '做显示' not in o and not e)
for file in ['-snapshot.json','--snapshot.json']:
 shutil.copy2(snapshot,root/file)
 run('连字符快照值-'+file,['git','--env',file],check=lambda o,e:o==files['git']+'\n' and not e)
run('默认纯路径',['git'],check=lambda o,e:o==files['git']+'\n' and not e)
run('全部路径',['-a','git'],check=lambda o,e:o==files['git']+'\n'+other+'\n' and not e)
# 只控制测试辅助命令的管道字节，不修改宿主控制台代码页，也不重编码 whichx 的输出。
def pwsh_utf8(expression):
 return f'$data = [Text.Encoding]::UTF8.GetBytes(({expression})); [Console]::OpenStandardOutput().Write($data, 0, $data.Length)'

# 两份安装，旧目录中的脚本还会转发到第三处。Shell 内另有同名函数。
def upgrade():
 name='xxShadowE01'
 filename=name+('.CMD' if win else '')
 first,second=(x/filename for x in bins)
 target=root/'previous release'/filename
 target.parent.mkdir()
 marker='@echo invoked>EXECUTED\n' if win else '#!/bin/sh\n: > EXECUTED\n'
 wrapper=(f'@rem older release %*\n@call "{target}" %*\n' if win else f"exec '{target}' \"$@\"\n")
 for file in (first,second,target):
  file.write_text(marker+(wrapper if file==first else ''),encoding='utf-8')
  if not win:file.chmod(0o755)
 env['PATHEXT']='.CMD;.EXE'
 try:
  run('升级后选中旧目录',['-a','--why',name],check=lambda o,e:'Selected:\n  '+str(first) in o and 'later PATH directory' in o and 'Get-Command' in o and 'type -t' in o and not e)
  def traced(o,e):
   r=json.loads(o)['result']
   a,b=r['candidates']
   return (not e and r['selected']==str(first) and a['trace']==dict(type='script',target=str(target),chain=[str(first),str(target)])
           and b['path']==str(second) and b['shadow']==dict(kind='later_path_directory',by=1) and 'shell_functions' in r['lookup']['skipped'])
  run('升级后核对转发线索',['-a','--why','--trace',name,'--json'],check=traced)
  if win:
   code='function xxShadowE01 { throw "must not call" }; $items = Get-Command -Name xxShadowE01 -All | ForEach-Object { if ($_.CommandType -eq "Function") { "function" } else { $_.Path } }; '
   code+=pwsh_utf8('$items -join [Environment]::NewLine')
   cmd=[a.pwsh,'-NoProfile','-NonInteractive','-Command',code]
  else:
   code='function xxShadowE01 { echo bad > EXECUTED; }; type -t -- xxShadowE01; type -a -p -- xxShadowE01'
   cmd=['/bin/bash','--noprofile','--norc','-c',code]
  run('原终端函数优先于两处安装',[],command=cmd,check=lambda o,e:o.splitlines()==['function',str(first),str(second)] and not e and not (root/'EXECUTED').exists())
 finally:
  env['PATHEXT']='.EXE'
upgrade()
run('全部路径NUL',['--all','git','-0'],check=lambda o,e:o==files['git']+'\0'+other+'\0' and not e)
run('显式兼容',['resolve','git'],check=lambda o,e:'Selected:\n  '+files['git'] in o and 'Candidates:' in o and not e)
for name in ['path','resolve','completion','man','--why']:
 run('同名消歧-'+name,['--',name],check=lambda o,e,name=name:o==files[name]+'\n' and not e)
run('多个名称保序',['git','中文工具😀','git'],check=lambda o,e:o==files['git']+'\n'+files['中文工具😀']+'\n'+files['git']+'\n' and not e)
run('错误后继续',['git','missing','a/b','中文工具😀'],3,check=lambda o,e:o==files['git']+'\n'+files['中文工具😀']+'\n' and 'missing' in e and 'a/b' in e)
run('直接stdin',['-'],body=b'git\nmissing\ngit\n',code=1,check=lambda o,e:o==(files['git']+'\n')*2 and 'missing' in e)
run('直接NUL输入输出',['-','--read0','-0'],body=b'git\0\0git',check=lambda o,e:o==(files['git']+'\0')*2 and not e)
run('直接NUL错误继续',['-','--read0','--json'],body=b'git\0a/b\0git\0',code=3,check=lambda o,e:len(o.splitlines())==3 and json.loads(o.splitlines()[1])['error']['code']=='invalid_command_name' and not e)
for args in [['git','--read0'],['-','git'],['git','--json','-0'],['--unknown-option'],[]]:run('用法-'+repr(args),args,2,check=lambda o,e:not o and bool(e))
run('未知名称是未命中',['unknown-name'],1,check=lambda o,e:not o and 'unknown-name' in e)
run('选项值不参与路由',['--env',str(snapshot),'git'],check=lambda o,e:o==files['git']+'\n' and not e)
run('verbose仍可见',['git','-v'],check=lambda o,e:o==files['git']+'\n' and 'PATH' in e)
run('quiet抑制富化',['git','--hash','-q'],check=lambda o,e:o==files['git']+'\n' and not e)
flags=['--trace','--probe-version','--stat','--hash','--relative','--why']
for mask in range(64):
 selected=[f for i,f in enumerate(flags) if mask&(1<<i)]
 direct=run('富化直接-'+str(mask),['git','--json',*selected],check=lambda o,e:json.loads(o)['result']['selected']==files['git'] and not e)
 legacy=run('富化显式-'+str(mask),['resolve','git','--json',*selected],check=lambda o,e:json.loads(o)['result']['selected']==files['git'] and not e)
 if direct['status']=='PASS' and legacy['status']=='PASS':
  if direct['stdout']!=legacy['stdout']:direct.update(status='FAIL',error='默认与显式入口JSON不同');save()
run('多名称JSONL模型',['git','missing','--json'],1,check=lambda o,e:len(o.splitlines())==2 and json.loads(o.splitlines()[0])['selected']==files['git'] and json.loads(o.splitlines()[1])['selected'] is None and 'tool' not in json.loads(o.splitlines()[0]) and not e)
# 逐条获取真正帮助例子，覆盖上游/重定向等价输入，不写profile。
example_count=0
for prefix in [[],['resolve'],['path'],['completion'],['man']]:
 h=run('帮助-'+str(prefix),[*prefix,'--help'],check=lambda o,e:'示例:' in o and '退出码:' in o and 'whichx man' in o and not e)
 for line in h.get('stdout','').split('示例:',1)[-1].splitlines():
  text=line.split('#',1)[0].strip()
  if text.startswith('cat tools.txt | whichx '):args=shlex.split(text.split('|',1)[1])[1:];body=(root/'tools.txt').read_bytes()
  elif text.startswith('whichx ') and not text.startswith('whichx —'):
   if '[' in text or '<' in text:continue
   args=shlex.split(text.split('|',1)[0].split('>',1)[0])[1:];body=b''
  else:continue
  if not args:continue
  example_count+=1;run('实际帮助示例-'+str(example_count),args,body=body)
# 真实PowerShell补全API消费生成脚本。
completion=root/'completion.ps1';completion.write_bytes(subprocess.check_output([str(exe),'completion','pwsh']))
ps=root/'completion-test.ps1';quote=lambda v:"'"+str(v).replace("'","''")+"'"
ps.write_text("$ErrorActionPreference='Stop'\n. "+quote(completion)+"\n"+r'''
$checks=@{
 'whichx --sta'='--stat'; 'whichx git --ha'='--hash';
 'whichx --env snapshot.json git --wh'='--why'; 'whichx -'='-a';
}
foreach($text in $checks.Keys){
 $matches=[System.Management.Automation.CommandCompletion]::CompleteInput($text,$text.Length,$null).CompletionMatches.CompletionText
 if($checks[$text] -notin $matches){throw "补全失败：$text => $matches"}
}
$text='whichx -- pa'
$matches=[System.Management.Automation.CommandCompletion]::CompleteInput($text,$text.Length,$null).CompletionMatches.CompletionText
if(-not @($matches | Where-Object { $_ -like 'path*' }).Count){throw "--后未补全查询名称：$matches"}
$text='whichx --env snap'
$matches=[System.Management.Automation.CommandCompletion]::CompleteInput($text,$text.Length,$null).CompletionMatches.CompletionText
if(-not @($matches | Where-Object { $_ -like '*snapshot.json*' }).Count){throw "--env未补全快照文件：$matches"}
'''+pwsh_utf8("'PowerShell补全通过'"),encoding='utf-8')
run('PowerShell真实补全',[],command=[a.pwsh,'-NoProfile','-File',str(ps)],check=lambda o,e:'补全通过' in o and not e)
if not win:
 bash=root/'completion.bash';bash.write_bytes(subprocess.check_output([str(exe),'completion','bash']))
 test=root/'completion-test.bash';test.write_text('set -euo pipefail\nsource '+shlex.quote(str(bash))+'\n'+r'''
COMP_WORDS=(whichx --sta);COMP_CWORD=1;_whichx_complete;[[ " ${COMPREPLY[*]} " == *' --stat '* ]]
COMP_WORDS=(whichx git --ha);COMP_CWORD=2;_whichx_complete;[[ " ${COMPREPLY[*]} " == *' --hash '* ]]
COMP_WORDS=(whichx --env snapshot.json git --wh);COMP_CWORD=4;_whichx_complete;[[ " ${COMPREPLY[*]} " == *' --why '* ]]
COMP_WORDS=(whichx -- pa);COMP_CWORD=2;_whichx_complete;[[ " ${COMPREPLY[*]} " == *' path '* ]]
printf '%s\n' 'Bash补全通过'
''',encoding='utf-8');run('Bash真实补全',[],command=['/bin/bash',str(test)],check=lambda o,e:'补全通过' in o and not e)
if not win:
 zsh=root/'completion.zsh';zsh.write_bytes(subprocess.check_output([str(exe),'completion','zsh']))
 assert a.zsh, 'Linux必须指定真实zsh以验收交付的补全脚本'
 zsh_path=Path(a.zsh).resolve();functions=zsh_path.parents[1]/'share'/'zsh'/'functions'
 run('zsh真实PTY补全',[],command=[sys.executable,str(Path(__file__).with_name('zsh_completion_probe.py')),
     '--zsh',str(zsh_path),'--script',str(zsh),'--functions',str(functions)],timeout=20,
     check=lambda o,e:json.loads(o)['failed']==0 and not e)
# Windows共用已合入的真实屏幕观察器，仅构造Whichx任务专属请求。
if win:
 out=report.parent/(report.stem+'-console');out.mkdir();copy=out/'中文产物目录'/'whichx.exe';copy.parent.mkdir();shutil.copy2(exe,copy)
 probe=repo/'scripts'/'tests'/'console-render-probe.py';console_rows=[]
 for ci,(args,expected,code,channel) in enumerate([(['-h'],'查找命令',0,'stdout'),(['中文工具😀','--env',str(snapshot)],'中文目录',0,'stdout'),(['--未知选项'],'未知选项',2,'stderr')]):
  for cp in [936,65001]:
   for shell in ['native','pwsh']:
    for redirects in ['console','stdout-file','stderr-file','files']:
     cmd=[str(copy),*args]
     if shell=='pwsh':cmd=[a.pwsh,'-NoProfile','-NonInteractive','-Command','& '+' '.join(quote(x) for x in cmd)+'; exit $LASTEXITCODE']
     name=f'{ci}-{cp}-{shell}-{redirects}';request=out/(name+'-request.json');target=out/(name+'.json');request.write_text(json.dumps(dict(command=cmd,cp=cp,expected=expected,report=str(target),channel=channel,redirects=redirects),ensure_ascii=False),encoding='utf-8')
     si=subprocess.STARTUPINFO();si.dwFlags=subprocess.STARTF_USESHOWWINDOW;si.wShowWindow=0
     r=subprocess.run([sys.executable,str(probe),'--worker',str(request)],capture_output=True,creationflags=subprocess.CREATE_NEW_CONSOLE,startupinfo=si,timeout=35)
     row=json.loads(target.read_text(encoding='utf-8')) if target.exists() else dict(error=r.stderr.decode('utf-8','replace'))
     passed=r.returncode==0 and row.get('has_expected') and row.get('controls_ok') and row.get('exit_code')==code and row.get('cp_before')==row.get('cp_after') and row.get('routes_ok') and row.get('bytes_ok')
     console_rows.append(dict(name=name,passed=bool(passed),evidence=str(target)))
  if ci==1:
   run('中文产物路径与非BMP精确字节',args,command=[str(copy),*args],check=lambda o,e:o==files['中文工具😀']+'\n' and not e)
 (out/'summary.json').write_text(json.dumps(dict(executable=str(copy),sha256=hashlib.sha256(copy.read_bytes()).hexdigest(),cases=console_rows,passed=sum(x['passed'] for x in console_rows),failed=sum(not x['passed'] for x in console_rows),scope='真实屏幕中文严格匹配；非BMPglyph受ReadConsoleOutputW限制不声称保真，字节流精确匹配'),ensure_ascii=False,indent=2),encoding='utf-8')
 rows.append(dict(name='Windows真实屏幕矩阵',status='PASS' if all(x['passed'] for x in console_rows) else 'FAIL',evidence=str(out/'summary.json')))
save();print(json.dumps(dict(passed=sum(x['status']=='PASS' for x in rows),failed=sum(x['status']=='FAIL' for x in rows),actual_help_examples=example_count),ensure_ascii=False));sys.exit(1 if any(x['status']!='PASS' for x in rows) else 0)
