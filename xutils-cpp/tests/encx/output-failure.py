"""用无读端的真实OS管道检验最终产物退出状态，不以内存Writer代替。"""
import argparse, hashlib, json, os, subprocess
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--exe',required=True);p.add_argument('--out',required=True);a=p.parse_args()
exe=Path(a.exe).resolve();root=Path(a.out).resolve();assert not root.exists();root.mkdir(parents=True)
source=root/'input.txt';source.write_bytes(b'hello\n')
rows=[]
cases=[(['--help'],None),(['--version'],None),(['completion','bash'],None),(['man'],None),([str(source)],None),(['--json',str(source)],None),(['--json','--unknown'],None),(['convert','-','--to','utf-8-bom'],b'hello\n')]
for args,data in cases:
 r,w=os.pipe();os.close(r)
 try: cp=subprocess.run([str(exe),*args],input=data,stdout=w,stderr=subprocess.PIPE,timeout=10)
 finally: os.close(w)
 expected=1 if os.name=='nt' else -13
 rows.append(dict(args=args,channel='stdout',exit=cp.returncode,expected=expected,stderr=cp.stderr.decode('utf-8','replace'),passed=cp.returncode==expected and (os.name!='nt' or cp.stderr.count('无法写入标准输出'.encode())==1)))
r,w=os.pipe();os.close(r)
try: cp=subprocess.run([str(exe),'--unknown'],stdout=subprocess.PIPE,stderr=w,timeout=10)
finally: os.close(w)
expected=1 if os.name=='nt' else -13
rows.append(dict(args=['--unknown'],channel='stderr',exit=cp.returncode,expected=expected,passed=cp.returncode==expected))
assert source.read_bytes()==b'hello\n'
report=dict(artifact=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows))
with (root/'summary.json').open('x',encoding='utf-8') as f:json.dump(report,f,ensure_ascii=False,indent=2)
print(report['passed'],'通过',report['failed'],'失败')
raise SystemExit(bool(report['failed']))
