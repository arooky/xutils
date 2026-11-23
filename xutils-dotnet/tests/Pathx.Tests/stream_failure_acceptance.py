"""对指定Pathx产物验证真实断管失败与长Unicode/NUL/CtrlZ字节，保留原始子进程诊断。"""
import argparse,base64,hashlib,json,os,subprocess
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable');p.add_argument('--report',required=True);a=p.parse_args();exe=Path(a.executable).resolve();rows=[]
for name,channel,args in [('stdout断管','stdout',['normalize','中文结果']),('stderr断管','stderr',['normalize',''])]:
 read,write=os.pipe();os.close(read)
 try:
  other='stderr' if channel=='stdout' else 'stdout';child=subprocess.Popen([str(exe),*args],**{channel:write,other:subprocess.PIPE});os.close(write);write=-1;out,err=child.communicate(timeout=10)
  row=dict(name=name,exit_code=child.returncode,stdout_base64=base64.b64encode(out or b'').decode(),stderr_base64=base64.b64encode(err or b'').decode(),passed=child.returncode==1)
  if channel=='stdout':row['passed']=row['passed'] and err=='pathx: 标准流读写失败。\n'.encode()
  rows.append(row)
 finally:
  if write!=-1:os.close(write)
  if 'child' in locals() and child.poll() is None:child.kill();child.communicate()
body='中'*16383+'😀边界/./末\0控制\x1a/./名\0';expected='中'*16383+'😀边界/末\0控制\x1a/名\0';child=subprocess.run([str(exe),'normalize','-','--read0','-0','--as','unix'],input=body.encode(),capture_output=True,timeout=10)
rows.append(dict(name='长Unicode与NUL/CtrlZ精确UTF8',exit_code=child.returncode,stdout_sha256=hashlib.sha256(child.stdout).hexdigest(),expected_sha256=hashlib.sha256(expected.encode()).hexdigest(),stderr_base64=base64.b64encode(child.stderr).decode(),passed=child.returncode==0 and child.stdout==expected.encode() and not child.stderr))
result=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows));Path(a.report).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(result,ensure_ascii=False,indent=2));raise SystemExit(1 if result['failed'] else 0)
