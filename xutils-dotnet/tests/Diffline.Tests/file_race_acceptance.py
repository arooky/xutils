"""Linux左右两侧各原子交换普通文件/FIFO、socket、链接，验证Diffline实际产物不阻塞、不跟随最终链接。"""
import argparse,base64,ctypes as c,hashlib,json,os,subprocess,tempfile,threading,socket
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--report',type=Path,required=True);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--attempts',type=int,default=120);p.add_argument('--diagnose',action='store_true');a=p.parse_args()
assert os.name=='posix';exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False)
libc=c.CDLL(None,use_errno=True);libc.renameat2.argtypes=[c.c_int,c.c_char_p,c.c_int,c.c_char_p,c.c_uint]
rows=[];completed=False;flip_errors=[]
def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=completed,records=rows,flip_errors=flip_errors,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),diagnose=a.diagnose),ensure_ascii=False,indent=2),encoding='utf-8')
for mode in [side+'-'+kind for side in ['left','right'] for kind in ['fifo','socket','link']]:
 folder=root/mode;folder.mkdir();target=folder/'文本.txt';target.write_text('合成一行\n',encoding='utf-8');normal=folder/'参照.txt';normal.write_bytes(target.read_bytes())
 outside=folder/'__outside_boundary__.txt';outside.write_text('禁止跟随的不同文本\n',encoding='utf-8');alternate=folder/'alternate'
 if mode.endswith('fifo'):os.mkfifo(alternate)
 elif mode.endswith('socket'):
  with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as special:special.bind(str(alternate))
 else:alternate.symlink_to(outside)
 arguments=[str(target),str(normal)] if mode.startswith('left') else [str(normal),str(target)]
 stop=threading.Event()
 def flip():
  try:
   while not stop.is_set():
    if libc.renameat2(-100,os.fsencode(target),-100,os.fsencode(alternate),2):raise OSError(c.get_errno(),'renameat2')
  except Exception as error:flip_errors.append(repr(error))
 thread=threading.Thread(target=flip);thread.start()
 try:
  for index in range(a.attempts):
   child=subprocess.Popen([str(exe),'--json',*arguments],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env={'PATH':'/synthetic'})
   row=dict(mode=mode,attempt=index,passed=False);out=err=b''
   try:
    out,err=child.communicate(timeout=.8);value=json.loads(out.decode('utf-8','strict'))
    assert not err and child.returncode in [0,1,3,4],(child.returncode,value,err)
    if child.returncode in [0,1]:
     result=value['result'];assert child.returncode==0 and result['identical'] and result['added']==result['deleted']==result['changed']==0,result
    else:assert value['error']['code'] in ['not_a_file','not_found'],value
    row['passed']=True
   except subprocess.TimeoutExpired:
    child.kill();out,err=child.communicate();row['failure']='blocked-on-open'
   except Exception as error:
    row['failure']=repr(error)
    if child.poll() is None:child.kill();out,err=child.communicate()
   row.update(exit=child.returncode,stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode());rows.append(row);save()
   if not row['passed']:break
 finally:stop.set();thread.join()
 assert outside.read_text(encoding='utf-8')=='禁止跟随的不同文本\n'
completed=True;save();print(json.dumps(dict(passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),flip_errors=flip_errors),ensure_ascii=False))
failed=any(not r['passed'] for r in rows) or bool(flip_errors)
raise SystemExit(0 if a.diagnose and failed else 1 if a.diagnose or failed else 0)
