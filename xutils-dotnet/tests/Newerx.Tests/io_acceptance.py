"""Newerx不读stdin及真实双输出断管；保留原始双流。"""
import argparse,base64,hashlib,json,os,subprocess
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--report',type=Path,required=True);p.add_argument('--diagnose',action='store_true');a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[]
f=root/'中文😀.txt';f.touch();older=root/'旧产物.txt';older.touch();os.utime(f,(1577836830,1577836830));os.utime(older,(1577836800,1577836800));env={**os.environ,'NO_COLOR':'1'}
def save(name,r,good):rows.append(dict(name=name,exit=r.returncode,stdout_base64=base64.b64encode(r.stdout or b'').decode(),stderr_base64=base64.b64encode(r.stderr or b'').decode(),passed=bool(good)))
for name,data in [('stdin非法UTF8不消费',b'\xff\0'),('stdinUTF8不消费','中文😀'.encode())]:
 r=subprocess.run([str(exe),'--json',str(f),str(f)],input=data,capture_output=True,env=env,timeout=5);value=json.loads(r.stdout.decode('utf-8','strict'));save(name,r,r.returncode==1 and not r.stderr and value['result']['newer']=='equal')
bad=os.open(root/'只写输入',os.O_CREAT|os.O_WRONLY|os.O_TRUNC,0o600)
try:r=subprocess.run([str(exe),'--json',str(f),str(f)],stdin=bad,capture_output=True,env=env,timeout=5)
finally:os.close(bad)
value=json.loads(r.stdout.decode('utf-8','strict'));save('只写stdin不消费',r,r.returncode==1 and not r.stderr and value['result']['newer']=='equal')
# 配置参数需要读取文本，与比较只读metadata不同；非普通响应文件不得阻塞。
config=root/'参数.rsp';config.write_text('--json "'+str(f)+'" "'+str(f)+'"\n',encoding='utf-8')
r=subprocess.run([str(exe),'@'+str(config)],stdin=subprocess.DEVNULL,capture_output=True,env=env,timeout=5);save('普通响应文件',r,r.returncode==1 and not r.stderr and json.loads(r.stdout)['result']['newer']=='equal')
if os.name=='posix':
 for label,make in [('FIFO',lambda path:os.mkfifo(path)),('目录',lambda path:path.mkdir())]:
  special=root/('response-'+label);make(special);r=subprocess.run([str(exe),'@'+str(special)],stdin=subprocess.DEVNULL,capture_output=True,env=env,timeout=5);save('非普通响应文件-'+label,r,r.returncode==2 and b'Unhandled' not in r.stderr)
 link=root/'参数链接.rsp';link.symlink_to(config);r=subprocess.run([str(exe),'@'+str(link)],stdin=subprocess.DEVNULL,capture_output=True,env=env,timeout=5);save('响应文件合法链接',r,r.returncode==1 and not r.stderr and json.loads(r.stdout)['result']['newer']=='equal')
r=subprocess.run([str(exe),str(f),str(older)],stdin=subprocess.DEVNULL,capture_output=True,env=env,timeout=5);save('断管前比较成功正控制',r,r.returncode==0 and bool(r.stdout) and not r.stderr)
for channel in ['stdout','stderr']:
 read,write=os.pipe();os.close(read)
 try:child=subprocess.Popen([str(exe),*([str(f),str(older)] if channel=='stdout' else [str(f),str(root/'不存在中文')])],stdin=subprocess.DEVNULL,env=env,**{channel:write,('stderr' if channel=='stdout' else 'stdout'):subprocess.PIPE})
 finally:os.close(write)
 out,err=child.communicate(timeout=5);visible=(err if channel=='stdout' else out) or b'';rows.append(dict(name=channel+'断管',exit=child.returncode,other_base64=base64.b64encode(visible).decode(),passed=child.returncode==1 and b'System.' not in visible and b'Unhandled' not in visible))
report=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=True,records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows));a.report.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(report,ensure_ascii=False));raise SystemExit(0 if a.diagnose else int(bool(report['failed'])))
