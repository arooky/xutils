"""实际Diffline不可读stdin/严格字节与双输出断管；原始双流保留，不更改设备类型契约。"""
import argparse,base64,hashlib,json,os,subprocess
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--fixtures',required=True,type=Path);p.add_argument('--report',required=True,type=Path);p.add_argument('--diagnose',action='store_true');a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[]
file=root/'UTF8中文😀.txt';file.write_text('中文😀\n',encoding='utf-8');env={key:os.environ[key] for key in ['PATH','PATHEXT','SystemRoot','WINDIR','TEMP','TMP'] if key in os.environ};env.update(NO_COLOR='1')
def row(name,result,passed):rows.append(dict(name=name,exit=result.returncode,stdout_base64=base64.b64encode(result.stdout or b'').decode(),stderr_base64=base64.b64encode(result.stderr or b'').decode(),passed=bool(passed)))
bad=os.open(root/'只写输入.txt',os.O_CREAT|os.O_WRONLY|os.O_TRUNC,0o600)
try:r=subprocess.run([str(exe),'--json','-',str(file)],stdin=bad,stdout=subprocess.PIPE,stderr=subprocess.PIPE,cwd=root,env=env,timeout=5)
finally:os.close(bad)
try:value=json.loads(r.stdout.decode('utf-8','strict'));good=r.returncode==1 and not r.stderr and value['error']['code']=='io_error' and value['result'] is None
except (ValueError,KeyError):good=False
row('真实只写stdin句柄',r,good)
for label,data,code,error in [('合法中文非BMP',file.read_bytes(),0,None),('非法UTF8',b'\xff\n',3,'invalid_encoding')]:
 r=subprocess.run([str(exe),'--json','-',str(file)],input=data,capture_output=True,cwd=root,env=env,timeout=5)
 try:value=json.loads(r.stdout.decode('utf-8','strict'));good=r.returncode==code and not r.stderr and (value['result']['identical'] if error is None else value['error']['code']==error)
 except (ValueError,KeyError):good=False
 row(label,r,good)
for channel in ['stdout','stderr']:
 read,write=os.pipe();os.close(read)
 try:c=subprocess.Popen([str(exe),*([str(file),str(file)] if channel=='stdout' else [str(file),'不存在中文.txt'])],stdin=subprocess.DEVNULL,cwd=root,env=env,**{channel:write,('stderr' if channel=='stdout' else 'stdout'):subprocess.PIPE})
 finally:os.close(write)
 out,err=c.communicate(timeout=5);visible=(err if channel=='stdout' else out) or b''
 rows.append(dict(name=channel+'真实断管',exit=c.returncode,other_channel_base64=base64.b64encode(visible).decode(),passed=c.returncode==1 and b'System.' not in visible and b'Unhandled' not in visible))
result=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=True,diagnose=a.diagnose,records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows))
a.report.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(result,ensure_ascii=False,indent=2));raise SystemExit(0 if a.diagnose else int(bool(result['failed'])))
