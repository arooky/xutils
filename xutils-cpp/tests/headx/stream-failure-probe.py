"""实际关闭管道读端，验证帮助、工件及业务输出失败不会返回成功。"""
import argparse,base64,hashlib,json,os,subprocess
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('--executable',type=Path,required=True)
p.add_argument('--out',type=Path,required=True)
p.add_argument('--require-safe',action='store_true')
a=p.parse_args();exe=a.executable.resolve();rows=[]
for args in [['--help'],['--version'],['completion','bash'],['man'],['--json'],['--json','-'],['-']]:
 read,write=os.pipe();os.close(read)
 try:
  result=subprocess.run([str(exe),*args],input=b'example text\n',stdout=write,stderr=subprocess.PIPE,timeout=10)
 finally:os.close(write)
 rows.append(dict(argv=args,exit_code=result.returncode,stderr_base64=base64.b64encode(result.stderr).decode(),passed=(result.returncode==1 and '无法写入标准输出'.encode() in result.stderr) if os.name=='nt' else result.returncode in [1,-13]))
read,write=os.pipe();os.close(read)
try:
 result=subprocess.run([str(exe)],input=b'',stdout=subprocess.PIPE,stderr=write,timeout=10)
finally:os.close(write)
rows.append(dict(argv=[],closed_stream='stderr',exit_code=result.returncode,stdout_base64=base64.b64encode(result.stdout).decode(),passed=result.returncode==1 if os.name=='nt' else result.returncode in [1,-13]))
report=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows))
with a.out.open('x',encoding='utf-8') as f:json.dump(report,f,ensure_ascii=False,indent=2)
print(json.dumps({k:v for k,v in report.items() if k!='records'}))
if a.require_safe:assert report['failed']==0
