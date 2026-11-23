"""在私有PTY的真实zsh补全上下文按Tab，并读取ZLE BUFFER；不执行候选命令。"""
import argparse,json,os,pty,select,shlex,signal,time
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--zsh',required=True);p.add_argument('--script',required=True);p.add_argument('--functions',required=True);a=p.parse_args();rows=[];history=[]
zsh_root=Path(a.zsh).resolve().parents[2]
modules=[x for x in (zsh_root/'usr'/'lib').glob('*/zsh/*') if x.is_dir()]
zsh_home=Path(a.script).parent/'zsh-private-home';zsh_home.mkdir(exist_ok=True)
(zsh_home/'.zshenv').write_text('module_path=('+ ' '.join(shlex.quote(str(x)) for x in modules)+' $module_path)\n',encoding='utf-8')
(zsh_home/'.zshrc').write_text("PROMPT='READY> '\n",encoding='utf-8')
pid,fd=pty.fork()
if pid==0:os.execve(a.zsh,[a.zsh,'-d','-i'],{**os.environ,'TERM':'xterm-256color','PROMPT':'READY> ','ZDOTDIR':str(zsh_home)})
def read(seconds=0.3):
 deadline=time.monotonic()+seconds;data=b''
 while time.monotonic()<deadline:
  available,_,_=select.select([fd],[],[],min(.1,max(.001,deadline-time.monotonic())))
  if available:
   try:chunk=os.read(fd,65536)
   except OSError:break
   if not chunk:break
   data+=chunk
 history.append(data.decode('utf-8','replace'));return history[-1]
try:
 read()
 dirs=[x for x in Path(a.functions).rglob('*') if x.is_dir()]
 setup='fpath=('+ ' '.join(shlex.quote(str(x)) for x in dirs)+' $fpath); autoload -Uz compinit; compinit -D; source '+shlex.quote(a.script)+r'''; function _xutils_capture(){ zle -I; print -r -- "BUFFER:$BUFFER"; }; zle -N _xutils_capture; bindkey '^X' _xutils_capture; print 'XUTILS_READY' '''+'\n'
 os.write(fd,setup.encode());text=read(2);assert '\r\nXUTILS_READY\r\n' in text,text
 for query,expected in [('whichx --sta','whichx --stat'),('whichx git --ha','whichx git --hash'),('whichx --env snapshot.json git --wh','whichx --env snapshot.json git --why'),('whichx -- wx-p','whichx -- wx-path-sentinel')]:
  os.write(fd,(query+'\t').encode());read(.5);os.write(fd,b'\x18');text=read(.5);passed=('BUFFER:'+expected) in text;rows.append(dict(query=query,expected=expected,passed=passed,observed=text));os.write(fd,b'\x03');read(.2)
finally:
 try:os.write(fd,b'\x03exit\n')
 except OSError:pass
 deadline=time.monotonic()+2
 while time.monotonic()<deadline:
  if os.waitpid(pid,os.WNOHANG)[0]:break
  time.sleep(.05)
 else:os.kill(pid,signal.SIGKILL);os.waitpid(pid,0)
 os.close(fd)
print(json.dumps(dict(cases=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows),transcript=history),ensure_ascii=False));raise SystemExit(1 if not rows or any(not x['passed'] for x in rows) else 0)
