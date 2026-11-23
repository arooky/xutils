"""标准流合成AOT Probe的跨平台字节、恢复、异步及真实断管门禁。"""
import argparse,base64,hashlib,json,os,subprocess
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable');p.add_argument('--report',required=True);a=p.parse_args();exe=str(Path(a.executable).resolve());rows=[];nl='\r\n' if os.name=='nt' else '\n';text='中文结果😀'+nl
cases=[('stdout',[],b'',0,text.encode(),b''),('stderr',['--error'],b'',2,b'',('中文错误😀'+nl).encode()),('echo',['--echo'],'中文😀\r\n第二条\n末条'.encode(),0,('中文😀'+nl+'第二条'+nl+'末条'+nl).encode(),b''),('NUL和CtrlZ字节',['--read0'],'中\0文\n😀\x1a尾\0'.encode(),0,'中\0文\n😀\x1a尾\0'.encode(),b''),('raw',['--raw'],b'',0,bytes([0,255,13,10,0,128]),b''),('恢复与宿主句柄',['--restore-check'],b'',0,(text+'AFTER'+nl).encode(),b''),('异步作用域',['--async'],b'',0,text.encode(),b'')]
for name,args,body,expected,out,err in cases:
 row=dict(name=name,command=[exe,*args],expected=expected,passed=False);rows.append(row)
 try:
  child=subprocess.run(row['command'],input=body,capture_output=True,timeout=10);row.update(exit_code=child.returncode,stdout_base64=base64.b64encode(child.stdout).decode(),stderr_base64=base64.b64encode(child.stderr).decode());assert child.returncode==expected and child.stdout==out and child.stderr==err,(child.returncode,child.stdout,child.stderr);row['passed']=True
 except Exception as error:row['error']=repr(error)
read,write=os.pipe();os.close(read);row=dict(name='真实无读端管道',command=[exe],expected=1,passed=False);rows.append(row)
try:
 child=subprocess.Popen([exe],stdout=write,stderr=subprocess.PIPE);os.close(write);write=-1;_,err=child.communicate(timeout=10);row.update(exit_code=child.returncode,stderr_base64=base64.b64encode(err).decode());assert child.returncode==1 and err==b'stream-error\n',(child.returncode,err);row['passed']=True
except Exception as error:
 row['error']=repr(error)
 if 'child' in locals() and child.poll() is None:child.kill();child.communicate()
finally:
 if write!=-1:os.close(write)
result=dict(executable=exe,sha256=hashlib.sha256(Path(exe).read_bytes()).hexdigest(),platform='win-x64' if os.name=='nt' else 'linux-x64',records=rows,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows));Path(a.report).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(result,ensure_ascii=False,indent=2));raise SystemExit(1 if result['failed'] else 0)
