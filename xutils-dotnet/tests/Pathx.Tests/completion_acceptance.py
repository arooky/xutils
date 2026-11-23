"""消费指定Pathx产物补全；shell环境私有，不改profile，不执行候选命令。"""
import argparse,hashlib,json,os,re,shlex,subprocess,time
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable');p.add_argument('--fixtures',required=True);p.add_argument('--report',required=True);p.add_argument('--bash');p.add_argument('--pwsh');p.add_argument('--zsh');p.add_argument('--zsh-functions');a=p.parse_args();exe=str(Path(a.executable).resolve());root=Path(a.fixtures).resolve();root.mkdir(parents=True,exist_ok=False);rows=[];history=[]
(root/'__px_中文 空格;.txt').write_text('补全哨兵，不执行',encoding='utf-8')
initial_hash=hashlib.sha256(Path(exe).read_bytes()).hexdigest()
cases=[('root',['norm'],['normalize']),('前置风格',['--as','unix','norm'],['normalize']),('规范化风格',['normalize','--a'],['--as']),('相对路径拒绝read0',['relative','--rea'],[]),('resolve拒绝风格',['resolve','--a'],[]),('物理解析',['resolve','--phy'],['--physical']),('shell枚举',['completion','zs'],['zsh']),('shell完成',['completion','zsh','--h'],['--help']),('shell帮助',['completion','--h'],['--help']),('手册无JSON',['man','--j'],[]),('引用方言',['quote','file','--shell','pow'],['powershell']),('自由扩展名',['change-extension','file','--to','un'],[]),('相对基准',['relative','from','to','--ba'],['--base'])]
def invoke(command):
 child=subprocess.run(command,cwd=root,capture_output=True,timeout=30,env={**os.environ,'NO_COLOR':'1','PATH':str(Path(exe).parent)+os.pathsep+os.environ['PATH']});assert child.returncode==0 and not child.stderr,(command,child.returncode,child.stdout,child.stderr);return child.stdout.decode('utf-8-sig')
def record(shell,name,actual,expected):rows.append(dict(shell=shell,name=name,actual=actual,expected=expected,passed=sorted(actual)==sorted(expected)))
for shell,path in [('bash',a.bash),('pwsh',a.pwsh),('zsh',a.zsh)]:
 if not path:continue
 script=root/('completion.'+('ps1' if shell=='pwsh' else shell));script.write_text(invoke([exe,'completion',shell]),encoding='utf-8',newline='\n')
 if shell=='bash':
  text='set -e\nsource '+shlex.quote(str(script))+'\n'
  for i,(name,tokens,expected) in enumerate(cases):
   words=['pathx',*tokens];text+='COMP_WORDS=('+ ' '.join(shlex.quote(x) for x in words)+'); COMP_CWORD='+str(len(words)-1)+'; _pathx_complete || :; printf "CASE '+str(i)+'\\n"; printf "ITEM:%s\\n" "${COMPREPLY[@]}"; printf "END\\n"\n'
  driver=root/'bash-driver.sh';driver.write_text(text,encoding='utf-8',newline='\n');out=invoke([path,'--noprofile','--norc',str(driver)]);(root/'bash-output.txt').write_text(out,encoding='utf-8');sections=out.split('CASE ')[1:]
  assert len(sections)==len(cases),out
  for (name,tokens,expected),section in zip(cases,sections):record(shell,name,[x[5:] for x in section.splitlines() if x.startswith('ITEM:') and x!='ITEM:'],expected)
 elif shell=='pwsh':
  quote=lambda s:"'"+s.replace("'","''")+"'";queries=[dict(name=name,text='pathx '+' '.join(tokens)) for name,tokens,_ in cases];data=root/'queries.json';data.write_text(json.dumps(queries,ensure_ascii=False),encoding='utf-8');driver=root/'pwsh-driver.ps1';driver.write_text('. '+quote(str(script))+'\n$rows=@();foreach($q in (Get-Content -LiteralPath '+quote(str(data))+' -Raw|ConvertFrom-Json)){$c=TabExpansion2 $q.text $q.text.Length;$rows+=@{name=$q.name;values=@($c.CompletionMatches|ForEach-Object CompletionText)}};ConvertTo-Json -InputObject $rows -Depth 5',encoding='utf-8');out=invoke([path,'-NoProfile','-NonInteractive','-File',str(driver)]);(root/'pwsh-output.json').write_text(out,encoding='utf-8');values=json.loads(out)
  for (name,_,expected),value in zip(cases,values):record(shell,name,value['values'],expected)
  extra=root/'pwsh-extra.ps1';extra.write_text('. '+quote(str(script))+"\n$ErrorActionPreference='Stop';$rows=@();foreach($q in @('pathx completion zsh ','pathx normalize __px_')){$c=TabExpansion2 $q $q.Length;$rows+=,@($c.CompletionMatches|ForEach-Object CompletionText)};ConvertTo-Json -InputObject $rows -Depth 5",encoding='utf-8');extras=json.loads(invoke([path,'-NoProfile','-NonInteractive','-File',str(extra)]));record(shell,'完成shell后仅帮助',extras[0],['--help','-h']);items=extras[1];rows.append(dict(shell=shell,name='路径含空格与分号',actual=items,passed=len(items)==1 and items[0].startswith("'") and items[0].endswith("'") and '__px_中文 空格;.txt' in items[0]))
 else:
  import pty,select,signal
  zroot=Path(path).resolve().parents[2];home=root/'zsh-home';home.mkdir();modules=[x for x in (zroot/'usr/lib').glob('*/zsh/*') if x.is_dir()];(home/'.zshenv').write_text('module_path=('+' '.join(shlex.quote(str(x)) for x in modules)+' $module_path)\n',encoding='utf-8');(home/'.zshrc').write_text("PROMPT='READY> '\n",encoding='utf-8')
  pid,fd=pty.fork()
  if pid==0:os.chdir(root);os.execve(path,[path,'-d','-i'],{**os.environ,'TERM':'xterm-256color','ZDOTDIR':str(home)})
  def read(seconds=.25):
   until=time.monotonic()+seconds;body=b''
   while time.monotonic()<until:
    ready,_,_=select.select([fd],[],[],min(.05,max(.001,until-time.monotonic())))
    if ready:
     try:part=os.read(fd,65536)
     except OSError:break
     if not part:break
     body+=part
   text=body.decode('utf-8','replace');history.append(text);return text
  try:
   read();dirs=[x for x in Path(a.zsh_functions).rglob('*') if x.is_dir()];setup='fpath=('+' '.join(shlex.quote(str(x)) for x in dirs)+' $fpath);autoload -Uz compinit;compinit -D;source '+shlex.quote(str(script))+r''';bindkey -e;KEYTIMEOUT=1;function _xutils_capture(){zle -I;print -r -- "BUFFER:$BUFFER";};zle -N _xutils_capture;bindkey '^X' _xutils_capture;print 'XUTILS_READY' '''+'\n';os.write(fd,setup.encode());assert '\r\nXUTILS_READY\r\n' in read(2)
   for name,tokens,expected in cases:
    query='pathx '+' '.join(tokens);os.write(fd,(query+'\t').encode());read(.3);os.write(fd,b'\x18');observed=read(.3);target=query if not expected else ' '.join(query.split(' ')[:-1]+expected)
    buffers=re.findall(r'BUFFER:([^\r\n]*)',observed);rows.append(dict(shell=shell,name=name,query=query,expected=target,observed=observed,passed=any(value.rstrip()==target.rstrip() for value in buffers)));os.write(fd,b'\x03');read(.1)
   query='pathx normalize __px_';os.write(fd,(query+'\t').encode());read(.3);os.write(fd,b'\x18');observed=read(.3);buffers=re.findall(r'BUFFER:([^\r\n]*)',observed);rows.append(dict(shell=shell,name='路径含空格与分号',observed=observed,passed=any(shlex.split(value)==['pathx','normalize','__px_中文 空格;.txt'] for value in buffers)));os.write(fd,b'\x03');read(.1)
  finally:
   try:os.write(fd,b'\x03exit\n')
   except OSError:pass
   until=time.monotonic()+2
   while time.monotonic()<until:
    if os.waitpid(pid,os.WNOHANG)[0]:break
    time.sleep(.05)
   else:os.kill(pid,signal.SIGKILL);os.waitpid(pid,0)
   os.close(fd)
assert hashlib.sha256(Path(exe).read_bytes()).hexdigest()==initial_hash,'被测产物发生变化'
result=dict(executable=exe,sha256=initial_hash,records=rows,transcript=history,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows));Path(a.report).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(result,ensure_ascii=False,indent=2));raise SystemExit(1 if not rows or result['failed'] else 0)
