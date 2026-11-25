"""Linux原子交换普通文件/FIFO与目录/链接，验证Linex实际产物不阻塞、不越过重解析点。"""
import argparse,base64,ctypes as c,hashlib,json,os,subprocess,tempfile,threading,socket
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--report',type=Path,required=True);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--attempts',type=int,default=120);p.add_argument('--diagnose',action='store_true');a=p.parse_args()
assert os.name=='posix';exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False)
libc=c.CDLL(None,use_errno=True);libc.renameat2.argtypes=[c.c_int,c.c_char_p,c.c_int,c.c_char_p,c.c_uint]
rows=[];completed=False;flip_errors=[]
def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=completed,records=rows,flip_errors=flip_errors,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),diagnose=a.diagnose),ensure_ascii=False,indent=2),encoding='utf-8')
for mode in ['explicit-file-fifo','directory-file-fifo','root-directory-link','nested-directory-link','explicit-file-socket','directory-file-socket']:
 folder=root/mode;folder.mkdir();scan=folder/'scan';scan.mkdir();outside=folder/'outside';outside.mkdir();(outside/'__outside_boundary__.txt').write_text('不应读取\n'*5,encoding='utf-8')
 if mode.endswith(('fifo','socket')):
  target=scan/'文本.txt';target.write_text('合成一行\n',encoding='utf-8');alternate=folder/'alternate'
  if mode.endswith('fifo'):os.mkfifo(alternate)
  else:
   with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as special:special.bind(str(alternate))
  argument=str(target) if mode.startswith('explicit') else str(scan)
 else:
  target=scan if mode.startswith('root') else scan/'subdir'
  if target!=scan:target.mkdir()
  (target/'safe.txt').write_text('合成一行\n',encoding='utf-8');alternate=folder/'alternate';alternate.symlink_to(outside,target_is_directory=True);argument=str(scan)
 stop=threading.Event()
 def flip():
  try:
   while not stop.is_set():
    if libc.renameat2(-100,os.fsencode(target),-100,os.fsencode(alternate),2):raise OSError(c.get_errno(),'renameat2')
  except Exception as error:flip_errors.append(repr(error))
 thread=threading.Thread(target=flip);thread.start()
 try:
  for index in range(a.attempts):
   child=subprocess.Popen([str(exe),'--json',argument],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env={'PATH':'/synthetic'})
   row=dict(mode=mode,attempt=index,passed=False);out=err=b''
   try:
    out,err=child.communicate(timeout=.8);value=json.loads(out.decode('utf-8','strict'))
    assert not err and child.returncode in [0,1,3,4],(child.returncode,value,err)
    if child.returncode in [0,1]:
     result=value['result'];assert not any('__outside_boundary__' in item['path'] for item in result['items']),result
     assert result['lines']<=1 and result['files']<=1,result
     if mode.startswith('explicit-file-'):assert child.returncode==0 and result['lines']==1,result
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
 assert (outside/'__outside_boundary__.txt').read_text(encoding='utf-8')=='不应读取\n'*5
completed=True;save();print(json.dumps(dict(passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),flip_errors=flip_errors),ensure_ascii=False))
failed=any(not r['passed'] for r in rows) or bool(flip_errors)
raise SystemExit(0 if a.diagnose and failed else 1 if a.diagnose or failed else 0)
