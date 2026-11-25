"""Win/Linux实际AOT元数据与目录链接切换（Linux原子交换；Windows三步改名、只重试观察器改名冲突；产品严格0/1/3/4且不得返回部分赢家）；只用合成时间，不读取内容。"""
import argparse,base64,ctypes as c,hashlib,json,os,subprocess,threading,time
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--report',required=True,type=Path);p.add_argument('--fixtures',required=True,type=Path);p.add_argument('--attempts',type=int,default=120);p.add_argument('--diagnose',action='store_true');a=p.parse_args()
exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False)
libc=None
if os.name=='posix':
 libc=c.CDLL(None,use_errno=True);libc.renameat2.argtypes=[c.c_int,c.c_char_p,c.c_int,c.c_char_p,c.c_uint]
rows=[];flip_errors=[];rename_retries=[];completed=False
old=1577836800;middle=2524608000;future=4070908800

def stamp(path,value):os.utime(path,(value,value))
def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=completed,records=rows,flip_errors=flip_errors,rename_retries=rename_retries,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows)),ensure_ascii=False,indent=2),encoding='utf-8')
for mode in [side+'-'+kind for side in ['first','second'] for kind in ['node-link','root-link','nested-link','ancestor-link']]:
 folder=root/mode;folder.mkdir();target=folder/'target';alternate=folder/'alternate';outside=folder/'__outside_boundary__';reference=folder/'reference'
 recursive=not mode.endswith('node-link')
 if recursive:
  target.mkdir();outside.mkdir();reference.mkdir();(outside/'sentinel').touch();stamp(outside/'sentinel',future);stamp(outside,future)
  if mode.endswith('nested-link'):
   (target/'sub').mkdir();swap=target/'sub';alternate=target/'alternate';alternate.symlink_to(outside,target_is_directory=True);stamp(swap,old)
  elif mode.endswith('ancestor-link'):
   (target/'sub').mkdir();(target/'sub'/'leaf').touch();stamp(target/'sub'/'leaf',old);stamp(target/'sub',old);swap=target;alternate.symlink_to(outside,target_is_directory=True)
  else:swap=target;alternate.symlink_to(outside,target_is_directory=True)
 else:
  target.touch();outside.touch();reference.touch();stamp(outside,future);swap=target;alternate.symlink_to(outside)
 stamp(target,old);stamp(reference,middle)
 stop=threading.Event()
 def flip():
  try:
   while not stop.is_set():
    if libc is not None:
     if libc.renameat2(-100,os.fsencode(swap),-100,os.fsencode(alternate),2):raise OSError(c.get_errno(),'renameat2')
    else:
     holding=folder/'holding'
     for source,destination in [(swap,holding),(alternate,swap),(holding,alternate)]:
      deadline=time.monotonic()+5
      while True:
       try:os.rename(source,destination);break
       except PermissionError as error:
        # Windows目录改名在后代句柄存在时可暂时拒绝；保持当前三步交换阶段，不能丢下半次交换。
        rename_retries.append(dict(mode=mode,winerror=error.winerror))
        if time.monotonic()>deadline:raise
        time.sleep(.0001)
  except Exception as error:flip_errors.append(repr(error))
 thread=threading.Thread(target=flip);thread.start()
 try:
  for index in range(a.attempts):
   args=[str(target),str(reference)] if mode.startswith('first') else [str(reference),str(target)]
   if recursive:args.insert(0,'--recursive')
   child=subprocess.Popen([str(exe),'--json',*args],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE);row=dict(mode=mode,attempt=index,passed=False);out=err=b''
   try:
    out,err=child.communicate(timeout=3);value=json.loads(out.decode('utf-8','strict'));assert not err and child.returncode in [0,1,3,4],(child.returncode,value,err)
    if child.returncode in [0,1]:
     result=value['result'];expected='second' if mode.startswith('first') else 'first';assert result['newer']==expected,result
     key='first_mtime' if mode.startswith('first') else 'second_mtime';assert not result[key].startswith('2099'),result
     assert '__outside_boundary__' not in json.dumps(result),result
    else:assert value['result'] is None and value['error']['code'] in ['not_a_file','not_found'],value
    row['passed']=True
   except subprocess.TimeoutExpired:child.kill();out,err=child.communicate();row['failure']='blocked-metadata'
   except Exception as error:row['failure']=repr(error)
   row.update(exit=child.returncode,stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode());rows.append(row);save()
   if not row['passed']:break
 finally:stop.set();thread.join()
completed=True;save();bad=any(not r['passed'] for r in rows) or bool(flip_errors);print(json.dumps(dict(passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),flip_errors=flip_errors)));raise SystemExit(0 if a.diagnose and bad else 1 if a.diagnose or bad else 0)
