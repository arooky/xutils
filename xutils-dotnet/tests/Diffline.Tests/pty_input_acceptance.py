"""Linux控制PTY stdin严格字节/EOF/CtrlC；cat正控制证明实际输入，保全termios与原始双输出。"""
import argparse,base64,fcntl,hashlib,json,os,pty,signal,subprocess,sys,termios,time,tempfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--report',required=True,type=Path);a=p.parse_args();assert sys.platform.startswith('linux');exe=a.executable.resolve();rows=[];complete=False

def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=complete,records=rows,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),scope='私有控制PTY；长行600汉字仍在默认内核行规程容量内。未修改termios；重定向更长字节另测。'),ensure_ascii=False,indent=2),encoding='utf-8')
def run(name,data,expected=None,cancel=False,control=False):
 master,slave=pty.openpty();before=termios.tcgetattr(master)
 def attach():os.setsid();fcntl.ioctl(0,termios.TIOCSCTTY,0)
 reference=Path(tempfile.mkdtemp(prefix='diffline-pty-'))/'参照.txt';reference.write_bytes(data if expected is not None else b'valid\n')
 child=subprocess.Popen(['/usr/bin/cat'] if control else [str(exe),'--json','-',str(reference)],stdin=slave,stdout=subprocess.PIPE,stderr=subprocess.PIPE,preexec_fn=attach,env={'PATH':'/usr/bin:/bin','NO_COLOR':'1'});os.close(slave)
 row=dict(name=name,passed=False);rows.append(row)
 try:
  os.write(master,data);time.sleep(.1);during=termios.tcgetattr(master)
  os.write(master,b'\x03' if cancel else b'\x04')
  timed=False
  try:out,err=child.communicate(timeout=3)
  except subprocess.TimeoutExpired:timed=True;child.kill();out,err=child.communicate()
  after=termios.tcgetattr(master);row.update(exit=child.returncode,timed_out=timed,stdin_base64=base64.b64encode(data).decode(),stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode(),termios_before=repr(before),termios_during_read=repr(during),termios_after=repr(after))
  passed=not timed and not err and before==during==after
  if cancel:
   value=json.loads(out.decode('utf-8','strict'));passed &= child.returncode==1 and value['result'] is None and value['error']['code']=='cancelled'
  elif control:passed &= child.returncode==0 and out==data
  else:
   value=json.loads(out.decode('utf-8','strict'))
   if expected is None:passed &= child.returncode==3 and not value['ok'] and value['error']['code']=='invalid_encoding'
   else:
    result=value['result'];passed &= child.returncode==0 and result['identical'] and result['added']==result['deleted']==result['changed']==0
  row['passed']=bool(passed)
 except Exception as error:row['failure']=repr(error)
 finally:
  if child.poll() is None:child.kill();child.wait()
  os.close(master);reference.unlink();reference.parent.rmdir();save()
for label,data in [('valid','中文😀\n'.encode('utf-8')),('invalid',b'\xff\n')]:run('cat正控制-'+label,data,control=True)
for name,data,value in [
 ('中文非BMP','中文😀\n'.encode('utf-8'),dict(bytes=11,scalars=4,words=1,longest=3)),
 ('600汉字','中'*600+'😀\n',dict(bytes=1805,scalars=602,words=1,longest=601)),
 ('前导BOM',b'\xef\xbb\xbf'+ '中\n'.encode('utf-8'),dict(bytes=7,scalars=2,words=1,longest=1)),
 ('合法替代字符','\ufffd\n'.encode('utf-8'),dict(bytes=4,scalars=2,words=1,longest=1)),
 ('非法UTF8',b'\xff\n',None),
]:run(name,data.encode('utf-8') if isinstance(data,str) else data,value)
run('真实CtrlC','待取消😀\n'.encode('utf-8'),cancel=True)
complete=True;save();print(f'{sum(x["passed"] for x in rows)}通过，{sum(not x["passed"] for x in rows)}失败');raise SystemExit(int(any(not row['passed'] for row in rows)))
