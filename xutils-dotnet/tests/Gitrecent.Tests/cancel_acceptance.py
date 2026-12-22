"""真实SIGINT/Windows CtrlC只终止本次Git树；保留stdout/stderr、精确PID归属和原系统退出类别。"""
import argparse,base64,hashlib,json,os,shutil,signal,subprocess,sys,time
from pathlib import Path

def active_owned(pid,stub):
 if os.name=='posix':
  try:return os.readlink(f'/proc/{pid}/exe')==str(stub) and Path(f'/proc/{pid}/stat').read_text().rsplit(')',1)[1].split()[0]!='Z'
  except OSError:return False
 import ctypes as c
 from ctypes import wintypes as w
 k=c.WinDLL('kernel32',use_last_error=True)
 k.OpenProcess.argtypes=[w.DWORD,w.BOOL,w.DWORD];k.OpenProcess.restype=w.HANDLE
 k.WaitForSingleObject.argtypes=[w.HANDLE,w.DWORD];k.QueryFullProcessImageNameW.argtypes=[w.HANDLE,w.DWORD,w.LPWSTR,c.POINTER(w.DWORD)];k.CloseHandle.argtypes=[w.HANDLE]
 handle=k.OpenProcess(0x100000|0x1000,False,pid)
 if not handle:return False
 try:
  if k.WaitForSingleObject(handle,0)!=258:return False
  size=w.DWORD(32768);name=c.create_unicode_buffer(size.value)
  if not k.QueryFullProcessImageNameW(handle,0,name,c.byref(size)):raise c.WinError(c.get_last_error())
  return os.path.normcase(name.value)==os.path.normcase(str(stub))
 finally:k.CloseHandle(handle)

def worker(q):
 exe=Path(q['executable']);helper=Path(q['helper']);root=Path(q['fixtures']);root.mkdir(parents=True,exist_ok=False)
 (root/'bin').mkdir();(root/'repo').mkdir();stub=root/'bin'/('git.exe' if os.name=='nt' else 'git');shutil.copy2(helper,stub)
 if os.name=='posix':stub.chmod(0o755)
 journal=root/'events.jsonl'
 env={key:os.environ[key] for key in ['PATH','SystemRoot','WINDIR','TEMP','TMP'] if key in os.environ}
 env.update(PATH=str(root/'bin')+os.pathsep+env['PATH'],GITRECENT_PROBE_MODE='hang',GITRECENT_PROBE_JOURNAL=str(journal),NO_COLOR='1')
 if os.name=='nt':
  import ctypes as c
  from ctypes import wintypes as w
  k=c.WinDLL('kernel32',use_last_error=True);handler_type=c.WINFUNCTYPE(w.BOOL,w.DWORD)
  # 清除宿主继承的CTRL_C忽略属性，私有控制台内只让观察器自身忽略信号。
  if not k.SetConsoleCtrlHandler(None,False):raise c.WinError(c.get_last_error())
  k.SetConsoleCtrlHandler.argtypes=[handler_type,w.BOOL]
  @handler_type
  def ignore(event):return True
  if not k.SetConsoleCtrlHandler(ignore,True):raise c.WinError(c.get_last_error())
  before=[k.GetConsoleCP(),k.GetConsoleOutputCP()]
 child=None;events=[];result=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=False,passed=False)
 try:
  args=['--repo',str(root/'repo'),'--staged-content','a'] if q['content'] else ['--json',str(root/'repo')]
  result['args']=args
  child=subprocess.Popen([str(exe),*args],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env=env,start_new_session=os.name=='posix')
  deadline=time.monotonic()+10
  while time.monotonic()<deadline:
   try:events=[json.loads(line) for line in journal.read_text(encoding='utf-8').splitlines()]
   except (OSError,ValueError):events=[]
   if any(row['Mode']=='child' for row in events):break
   time.sleep(.02)
  assert any(row['Mode']=='child' for row in events),events
  start=time.monotonic()
  if os.name=='posix':os.kill(child.pid,signal.SIGINT)
  elif not k.GenerateConsoleCtrlEvent(0,0):raise c.WinError(c.get_last_error())
  timed=False
  try:out,err=child.communicate(timeout=8)
  except subprocess.TimeoutExpired:timed=True;child.kill();out,err=child.communicate()
  owned={row['Pid'] for row in events};deadline=time.monotonic()+3
  while time.monotonic()<deadline and any(active_owned(pid,stub) for pid in owned):time.sleep(.02)
  active=[pid for pid in owned if active_owned(pid,stub)]
  expected=[-2] if os.name=='posix' else [3221225786,-1073741510]
  result.update(exit=child.returncode,expected=expected,timed_out=timed,seconds_after_signal=time.monotonic()-start,
   owned_active_before_cleanup=active,events=events,stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode(),completed=True,
   passed=child.returncode in expected and not timed and not active and not out and not err)
  if os.name=='nt':
   after=[k.GetConsoleCP(),k.GetConsoleOutputCP()];result.update(cp_before=before,cp_after=after);result['passed'] &= before==after
 finally:
  Path(q['report']).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
  if child is not None and child.poll() is None:child.kill();child.wait()
  for pid in {row['Pid'] for row in events}:
   if not active_owned(pid,stub):continue
   if os.name=='posix':os.kill(pid,signal.SIGKILL)
   else:subprocess.run(['taskkill','/PID',str(pid),'/T','/F'],capture_output=True)
  if os.name=='nt':k.SetConsoleCtrlHandler(ignore,False)
 return 0 if result['passed'] else 1

def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',nargs='?',type=Path);p.add_argument('--helper',type=Path);p.add_argument('--fixtures',type=Path);p.add_argument('--report',type=Path);p.add_argument('--worker',type=Path);p.add_argument('--content',action='store_true');a=p.parse_args()
 if a.worker:return worker(json.loads(a.worker.read_text(encoding='utf-8')))
 q=dict(content=a.content,executable=str(a.executable.resolve()),helper=str(a.helper.resolve()),fixtures=str(a.fixtures.resolve()),report=str(a.report.resolve()))
 if os.name!='nt':return worker(q)
 request=a.report.with_suffix('.request.json');request.write_text(json.dumps(q,ensure_ascii=False),encoding='utf-8')
 startup=subprocess.STARTUPINFO();startup.dwFlags=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=0
 child=subprocess.run([sys.executable,str(Path(__file__).resolve()),'--worker',str(request)],capture_output=True,startupinfo=startup,creationflags=subprocess.CREATE_NEW_CONSOLE,timeout=25)
 a.report.with_suffix('.worker.stdout.bin').write_bytes(child.stdout);a.report.with_suffix('.worker.stderr.bin').write_bytes(child.stderr)
 if not a.report.exists():raise RuntimeError((child.returncode,child.stdout,child.stderr))
 return int(child.returncode!=0 or not json.loads(a.report.read_text(encoding='utf-8'))['passed'])
if __name__=='__main__':raise SystemExit(main())
