"""用真实CONIN$与WriteConsoleInputW事件验证Unicode输入、EOF和Ctrl+C；不改变用户控制台。"""
import argparse,base64,ctypes as c,hashlib,json,os,subprocess,sys,threading,time
from ctypes import wintypes as w
from pathlib import Path
class Character(c.Union):_fields_=[('unicode',w.WCHAR),('ascii',c.c_char)]
class Key(c.Structure):_fields_=[('down',w.BOOL),('repeat',w.WORD),('virtual',w.WORD),('scan',w.WORD),('char',Character),('control',w.DWORD)]
class EventData(c.Union):_fields_=[('key',Key),('padding',c.c_byte*16)]
class Event(c.Structure):_fields_=[('kind',w.WORD),('data',EventData)]
def worker(path):
 import msvcrt
 q=json.loads(Path(path).read_text(encoding='utf-8-sig'));k=c.WinDLL('kernel32',use_last_error=True)
 k.CreateFileW.argtypes=[w.LPCWSTR,w.DWORD,w.DWORD,c.c_void_p,w.DWORD,w.DWORD,w.HANDLE];k.CreateFileW.restype=w.HANDLE
 k.GetConsoleMode.argtypes=[w.HANDLE,c.POINTER(w.DWORD)];k.SetConsoleMode.argtypes=[w.HANDLE,w.DWORD]
 k.WriteConsoleInputW.argtypes=[w.HANDLE,c.POINTER(Event),w.DWORD,c.POINTER(w.DWORD)];k.GetNumberOfConsoleInputEvents.argtypes=[w.HANDLE,c.POINTER(w.DWORD)]
 handler_type=c.WINFUNCTYPE(w.BOOL,w.DWORD);k.SetConsoleCtrlHandler.argtypes=[handler_type,w.BOOL]
 def check(ok):
  if not ok:raise c.WinError(c.get_last_error())
 handle=k.CreateFileW('CONIN$',0xC0000000,3,None,3,0,None)
 if handle==c.c_void_p(-1).value:raise c.WinError(c.get_last_error())
 fd=msvcrt.open_osfhandle(handle,os.O_RDONLY|os.O_BINARY);os.set_inheritable(fd,True)
 mode=w.DWORD();check(k.GetConsoleMode(handle,c.byref(mode)));original_mode=mode.value
 check(k.SetConsoleMode(handle,(original_mode|3)&~4));check(k.SetConsoleCP(q['cp']));check(k.SetConsoleOutputCP(q['cp']))
 before=[k.GetConsoleCP(),k.GetConsoleOutputCP()];observed=[]
 @handler_type
 def ignore(event):return True
 check(k.SetConsoleCtrlHandler(ignore,True))
 def inject(text):
  units=text.encode('utf-16-le');events=[]
  for i in range(0,len(units),2):
   char=chr(int.from_bytes(units[i:i+2],'little'))
   for down in [1,0]:
    event=Event();event.kind=1;event.data.key.down=down;event.data.key.repeat=1;event.data.key.char.unicode=char;event.data.key.virtual=13 if char=='\r' else 90 if char=='\x1a' else 0;event.data.key.control=8 if char=='\x1a' else 0;events.append(event)
  array=(Event*len(events))(*events);written=w.DWORD();check(k.WriteConsoleInputW(handle,array,len(events),c.byref(written)));assert written.value==len(events);observed.append(dict(utf16_units=[int.from_bytes(units[i:i+2],'little') for i in range(0,len(units),2)],events_written=written.value))
 child=None;readers=[];captured={'stdout':bytearray(),'stderr':bytearray()};capture_errors=[]
 def drain(channel,stream):
  try:
   while True:
    block=stream.read(8192)
    if not block:break
    captured[channel].extend(block)
  except Exception as error:capture_errors.append(type(error).__name__+': '+str(error))
  finally:stream.close()
 try:
  child=subprocess.Popen(q['command'],stdin=fd,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env={**os.environ,'NO_COLOR':'1'})
  # 注入前持续排空两条pipe。否则长行超过匿名pipe容量时，产品阻塞在写输出，队尾按键无法继续消费。
  for channel in ['stdout','stderr']:
   thread=threading.Thread(target=drain,args=(channel,getattr(child,channel)),daemon=True);thread.start();readers.append(thread)
  started=time.monotonic()
  inject(q['line']+'\r')
  deadline=time.monotonic()+5;pending=w.DWORD()
  while time.monotonic()<deadline:
   check(k.GetNumberOfConsoleInputEvents(handle,c.byref(pending)))
   if not pending.value or child.poll() is not None:break
   time.sleep(.02)
  consumed_ms=round((time.monotonic()-started)*1000,3)
  time.sleep(.1);waiting=child.poll() is None
  if q['cancel']:check(k.GenerateConsoleCtrlEvent(0,0))
  else:inject('\x1a\r')
  timed_out=False
  try:child.wait(timeout=5)
  except subprocess.TimeoutExpired:timed_out=True;child.kill();child.wait()
  for thread in readers:thread.join(timeout=3)
  capture_complete=not any(thread.is_alive() for thread in readers)
  out,err=bytes(captured['stdout']),bytes(captured['stderr'])
  after=[k.GetConsoleCP(),k.GetConsoleOutputCP()];final_mode=w.DWORD();check(k.GetConsoleMode(handle,c.byref(final_mode)))
  result=dict(command=q['command'],cp=q['cp'],cancel=q['cancel'],input_line=q['line'],input_struct_bytes=c.sizeof(Event),injected_events=observed,echo_disabled=True,waited_for_more_input=waiting,events_consumed=pending.value==0,timed_out=timed_out,exit_code=child.returncode,stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode(),stdout=out.decode('utf-8','replace'),stderr=err.decode('utf-8','replace'),code_pages_before=before,code_pages_after=after,input_mode_before_child=(original_mode|3)&~4,input_mode_after_child=final_mode.value)
  result.update(capture_started_before_input=True,capture_complete=capture_complete,capture_errors=capture_errors,events_pending_before_end=pending.value,event_consumption_ms=consumed_ms)
  try:decoded=out.decode('utf-8','strict');result['utf8_valid']=True
  except UnicodeDecodeError:decoded='';result['utf8_valid']=False
  result['unicode_exact']=result['utf8_valid'] and decoded.replace('\r\n','\n')==q['line']+'\n';result['environment_preserved']=before==after and final_mode.value==((original_mode|3)&~4)
  Path(q['report']).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
 finally:
  if child is not None and child.poll() is None:child.kill();child.wait()
  for thread in readers:thread.join(timeout=3)
  k.SetConsoleCtrlHandler(ignore,False);k.SetConsoleMode(handle,original_mode);os.close(fd)
def main():
 p=argparse.ArgumentParser();p.add_argument('--worker');p.add_argument('--executable');p.add_argument('--argv-json',default='["normalize","-"]');p.add_argument('--out');p.add_argument('--diagnose',action='store_true');a=p.parse_args()
 if os.name!='nt':p.error('需要Windows')
 if a.worker:return worker(a.worker)
 out=Path(a.out).resolve();out.mkdir(parents=True,exist_ok=False);exe=str(Path(a.executable).resolve());argv=json.loads(a.argv_json);line='中文目录/子目录';rows=[];k=c.WinDLL('kernel32');before=[k.GetConsoleCP(),k.GetConsoleOutputCP()]
 for cp in [936,65001]:
  for cancel in [False,True]:
   name=str(cp)+('-cancel' if cancel else '-eof');request=out/(name+'-request.json');target=out/(name+'.json');request.write_text(json.dumps(dict(command=[exe,*argv],cp=cp,line=line,cancel=cancel,report=str(target)),ensure_ascii=False),encoding='utf-8');si=subprocess.STARTUPINFO();si.dwFlags=subprocess.STARTF_USESHOWWINDOW;si.wShowWindow=0
   proc=subprocess.run([sys.executable,str(Path(__file__).resolve()),'--worker',str(request)],creationflags=subprocess.CREATE_NEW_CONSOLE,startupinfo=si,capture_output=True,timeout=15)
   if proc.returncode or not target.exists():rows.append(dict(name=name,passed=False,infrastructure_error=proc.stderr.decode('utf-8','replace')));continue
   row=json.loads(target.read_text(encoding='utf-8'));row['passed']=row['capture_complete'] and not row['capture_errors'] and row['environment_preserved'] and row['events_consumed'] and row['waited_for_more_input'] and not row['timed_out'] and row['unicode_exact'] and row['stderr_base64']=='' and (row['exit_code'] in [3221225786,-1073741510] if cancel else row['exit_code']==0);rows.append(row)
 after=[k.GetConsoleCP(),k.GetConsoleOutputCP()];result=dict(executable=exe,sha256=hashlib.sha256(Path(exe).read_bytes()).hexdigest(),records=rows,parent_before=before,parent_after=after,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),scope='真实CONIN$键盘事件，回显关闭；UTF8重定向由独立外部门禁验证，非BMP字形不在此观察器内',diagnose=a.diagnose)
 infrastructure=any('infrastructure_error' in r or not r.get('capture_complete',True) or r.get('capture_errors') for r in rows)
 (out/'summary.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(result,ensure_ascii=False,indent=2));return 0 if before==after and not infrastructure and (a.diagnose or result['failed']==0) else 1
if __name__=='__main__':sys.exit(main())
