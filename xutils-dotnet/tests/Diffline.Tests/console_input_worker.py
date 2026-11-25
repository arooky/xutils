"""用真实CONIN$与WriteConsoleInputW事件验证Diffline Unicode输入、量度结果、代码页稳定、EOF和Ctrl+C；不改变用户控制台。"""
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
 # 私有控制台须清除继承的忽略Ctrl+C标志，否则控制事件不会送达产品。
 check(k.SetConsoleCtrlHandler(handler_type(),False))
 check(k.SetConsoleCtrlHandler(ignore,True))
 def inject(text):
  units=text.encode('utf-16-le');events=[]
  for i in range(0,len(units),2):
   char=chr(int.from_bytes(units[i:i+2],'little'))
   for down in [1,0]:
    event=Event();event.kind=1;event.data.key.down=down;event.data.key.repeat=1;event.data.key.char.unicode=char;event.data.key.virtual=13 if char=='\r' else 90 if char=='\x1a' else 0;event.data.key.control=8 if char=='\x1a' else 0;events.append(event)
  array=(Event*len(events))(*events);written=w.DWORD();check(k.WriteConsoleInputW(handle,array,len(events),c.byref(written)));assert written.value==len(events);observed.append(dict(utf16_units=[int.from_bytes(units[i:i+2],'little') for i in range(0,len(units),2)],events_written=written.value))
 child=None;readers=[];observations=[];monitor_stop=threading.Event();monitor_thread=None;captured={'stdout':bytearray(),'stderr':bytearray()};capture_errors=[]
 def drain(channel,stream):
  try:
   while True:
    block=stream.read1(8192)
    if not block:break
    captured[channel].extend(block)
  except Exception as error:capture_errors.append(type(error).__name__+': '+str(error))
  finally:stream.close()
 def monitor():
  while not monitor_stop.is_set():
   current=w.DWORD();check(k.GetConsoleMode(handle,c.byref(current)))
   observed_state=[k.GetConsoleCP(),k.GetConsoleOutputCP(),current.value]
   if not observations or observations[-1]!=observed_state:observations.append(observed_state)
   monitor_stop.wait(.002)
 try:
  child=subprocess.Popen(q['command'],stdin=fd,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env={**os.environ,'NO_COLOR':'1'})
  # 注入前持续排空两条pipe。否则长行超过匿名pipe容量时，产品阻塞在写输出，队尾按键无法继续消费。
  for channel in ['stdout','stderr']:
   thread=threading.Thread(target=drain,args=(channel,getattr(child,channel)),daemon=True);thread.start();readers.append(thread)
  monitor_thread=threading.Thread(target=monitor,daemon=True);monitor_thread.start()
  started=time.monotonic()
  inject(q['line']+'\r')
  deadline=time.monotonic()+5;pending=w.DWORD()
  while time.monotonic()<deadline:
   check(k.GetNumberOfConsoleInputEvents(handle,c.byref(pending)))
   if not pending.value or child.poll() is not None:break
   time.sleep(.02)
  consumed_ms=round((time.monotonic()-started)*1000,3)
  deadline=time.monotonic()+2 if q.get('require_output_before_eof') else time.monotonic()+.1
  while time.monotonic()<deadline:
   if q.get('require_output_before_eof') and b'\n' in captured['stdout']:break
   time.sleep(.01)
  before_end_out=bytes(captured['stdout']);before_end_err=bytes(captured['stderr'])
  waiting=child.poll() is None
  end_started=time.monotonic()
  if q['cancel']:check(k.GenerateConsoleCtrlEvent(0,0))
  else:inject('\x1a\r')
  timed_out=False
  try:child.wait(timeout=2 if q['cancel'] else 5)
  except subprocess.TimeoutExpired:timed_out=True;child.kill();child.wait()
  end_response_ms=(time.monotonic()-end_started)*1000
  for thread in readers:thread.join(timeout=3)
  capture_complete=not any(thread.is_alive() for thread in readers)
  out,err=bytes(captured['stdout']),bytes(captured['stderr'])
  after=[k.GetConsoleCP(),k.GetConsoleOutputCP()];final_mode=w.DWORD();check(k.GetConsoleMode(handle,c.byref(final_mode)))
  result=dict(command=q['command'],cp=q['cp'],cancel=q['cancel'],input_line=q['line'],input_struct_bytes=c.sizeof(Event),injected_events=observed,echo_disabled=True,waited_for_more_input=waiting,events_consumed=pending.value==0,timed_out=timed_out,exit_code=child.returncode,stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode(),stdout=out.decode('utf-8','replace'),stderr=err.decode('utf-8','replace'),code_pages_before=before,code_pages_after=after,input_mode_before_child=(original_mode|3)&~4,input_mode_after_child=final_mode.value)
  monitor_stop.set();monitor_thread.join(timeout=1)
  result.update(code_page_and_mode_observations=observations,environment_stable_during_read=bool(observations) and all(state==[*before,(original_mode|3)&~4] for state in observations),stdout_before_end_base64=base64.b64encode(before_end_out).decode(),stderr_before_end_base64=base64.b64encode(before_end_err).decode())
  result.update(capture_started_before_input=True,capture_complete=capture_complete,capture_errors=capture_errors,events_pending_before_end=pending.value,event_consumption_ms=consumed_ms,ctrl_c_delivery_enabled=True,cancel_response_ms=end_response_ms if q['cancel'] else None)
  try:decoded=out.decode('utf-8','strict');result['utf8_valid']=True
  except UnicodeDecodeError:decoded='';result['utf8_valid']=False
  result['unicode_exact']=result['utf8_valid'] and decoded.replace('\r\n','\n')==q['line']+'\n';result['environment_preserved']=before==after and final_mode.value==((original_mode|3)&~4)
  Path(q['report']).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
 finally:
  monitor_stop.set()
  if monitor_thread:monitor_thread.join(timeout=1)
  if child is not None and child.poll() is None:child.kill();child.wait()
  for thread in readers:thread.join(timeout=3)
  k.SetConsoleCtrlHandler(ignore,False);k.SetConsoleMode(handle,original_mode);os.close(fd)
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--worker',required=True);a=p.parse_args()
 if os.name!='nt':p.error('需要Windows真实控制台API')
 worker(a.worker)
