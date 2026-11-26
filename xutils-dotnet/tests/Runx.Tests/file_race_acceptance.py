"""记录output同句柄类型/链接回归；只在专属夹具中切换，不跟随目标删除。"""
import argparse,base64,hashlib,json,os,subprocess,sys,threading,time
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable',type=Path);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--report',type=Path,required=True);p.add_argument('--diagnose',action='store_true');p.add_argument('--iterations',type=int,default=240);a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False)
subprocess.run([str(exe),'--out',str(root/'record'),'--',sys.executable,'-c','import os;os.write(1,b"A"*16)'],check=True,capture_output=True)
cap=root/'record/stdout';outside=root/'outside';outside.write_bytes(b'SECRET-SYNTHETIC!');slot=root/'record/swap';stop=threading.Event();rows=[];errors=[]
# 普通链接始终拒绝；同时防读取链接目标。测试目标与原文件长度完全相同。
cap.unlink();cap.symlink_to(outside)
def invoke(name):
 try:
  r=subprocess.run([str(exe),'output',str(root/'record'),'--json'],capture_output=True,timeout=4)
  obj=json.loads(r.stdout) if r.stdout else {};payload=base64.b64decode((obj.get('result') or {}).get('base64',''))
  good=(r.returncode==0 and payload==b'A'*16) or r.returncode in [3,4,5,1] and not obj.get('ok',False)
  rows.append(dict(name=name,exit=r.returncode,passed=good,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode()))
 except subprocess.TimeoutExpired as error:rows.append(dict(name=name,passed=False,timed_out=True,stdout_base64=base64.b64encode(error.stdout or b'').decode()))
invoke('固定链接')
cap.unlink();cap.write_bytes(b'A'*16)
def swap():
 while not stop.is_set():
  for link in [True,False]:
   if stop.is_set():break
   try:
    if os.path.lexists(slot):slot.unlink()
    if link:slot.symlink_to(outside)
    else:slot.write_bytes(b'A'*16)
    os.replace(slot,cap)
   except (PermissionError,FileNotFoundError):pass
   except OSError as e:errors.append(str(e));stop.set()
t=threading.Thread(target=swap);t.start()
try:
 for i in range(a.iterations):invoke('链接交换-'+str(i))
finally:stop.set();t.join()
if os.path.lexists(cap):cap.unlink()
if os.name!='nt':
 import socket
 for kind in ['fifo','socket']:
  server=None
  if kind=='fifo':os.mkfifo(cap)
  else:server=socket.socket(socket.AF_UNIX);server.bind(str(cap))
  invoke('固定'+kind)
  if server:server.close()
  cap.unlink()
cap.write_bytes(b'A'*16);invoke('恢复普通文件')
assert outside.read_bytes()==b'SECRET-SYNTHETIC!'
report=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,errors=errors,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows))
a.report.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(dict(passed=report['passed'],failed=report['failed'],errors=errors)));sys.exit(int(bool(report['failed'] or errors) and not a.diagnose))
