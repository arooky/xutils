import argparse,base64,hashlib,json,os,socket,subprocess,time
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable',type=Path);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--report',type=Path,required=True);p.add_argument('--diagnose',action='store_true');a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[]
for name,text in [('diffline','left\n'),('diffline.exe','left\n'),('other','right\n'),('equal','left\n'),('--man','left\n'),('@literal','right\n')]: (root/name).write_text(text,encoding='utf-8')
def run(name,args,expected,check=lambda v:True,data=None,timeout=5):
 started=time.monotonic();r=dict(name=name,argv=args,cwd=str(root),expected_exit=expected,passed=False);rows.append(r)
 try:
  child=subprocess.run([str(exe),*args],input=data,capture_output=True,cwd=root,timeout=timeout)
  r.update(exit=child.returncode,stdout_base64=base64.b64encode(child.stdout).decode(),stderr_base64=base64.b64encode(child.stderr).decode())
  machine='--json' in args or args==['@valid.rsp'] or args==['@outer.rsp'] or args==['@repeat.rsp'] or args==['@rsp-link']
  value=json.loads(child.stdout) if machine else child.stdout.decode('utf-8','strict')
  r['passed']=child.returncode==expected and not (child.stderr if machine or expected in [0,1] else child.stdout) and bool(check(value))
 except subprocess.TimeoutExpired as error:r.update(failure='timeout',stdout_base64=base64.b64encode(error.stdout or b'').decode(),stderr_base64=base64.b64encode(error.stderr or b'').decode())
 except Exception as error:r['failure']=repr(error)
 r['elapsed_ms']=(time.monotonic()-started)*1000
 a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows)),ensure_ascii=False,indent=2),encoding='utf-8')
for name in ['diffline','diffline.exe']:
 for args,expected in [([name,'other'],1),(['other',name],1),([name,'equal'],0),([name,name],0)]:run('人类身份-'+repr(args),args,expected,lambda v:dict(line.split(None,1) for line in v.splitlines())['left']==args[0] and dict(line.split(None,1) for line in v.splitlines())['right']==args[1])
 for left,right,expected in [(name,'other',1),('other',name,1),(name,'equal',0),(name,name,0)]:
  for prefix in [['--json'],['--json','--no-color'],['--json','--']]:
   run('JSON身份-'+repr(prefix+[left,right]),prefix+[left,right],expected,lambda v:v['result']['left']==left and v['result']['right']==right and v['result']['identical']==(expected==0) and v['ok']==(expected==0))
 for side in ['left','right']:
  args=['--json',*(['-',name] if side=='left' else [name,'-'])];run('stdin身份-'+name+'-'+side,args,0,lambda v:v['result']['identical'],data=b'left\n')
run('字面@和--',['--json','--','--man','@literal'],1,lambda v:v['result']['left']=='--man' and v['result']['right']=='@literal')
(root/'valid.rsp').write_text('--json diffline other',encoding='utf-8');(root/'outer.rsp').write_text('@valid.rsp',encoding='utf-8');(root/'flags.rsp').write_text('--json',encoding='utf-8');(root/'repeat.rsp').write_text('@flags.rsp @flags.rsp diffline other',encoding='utf-8')
for name in ['valid.rsp','outer.rsp','repeat.rsp']:run('响应-'+name,['@'+name],1,lambda v:v['result']['left']=='diffline' and v['result']['right']=='other')
for name,text in [('cycle.rsp','@cycle.rsp'),('cycle-a.rsp','@cycle-b.rsp'),('cycle-b.rsp','@cycle-a.rsp')]: (root/name).write_text(text,encoding='utf-8')
for name in ['cycle.rsp','cycle-a.rsp']:run('循环-'+name,['@'+name],2,lambda v:True,timeout=.7)
(root/'rsp-dir').mkdir();run('目录响应',['@rsp-dir'],2)
if os.name=='posix':
 os.mkfifo(root/'rsp-fifo');run('FIFO响应',['@rsp-fifo'],2,timeout=.7)
 with socket.socket(socket.AF_UNIX) as endpoint:endpoint.bind(str(root/'rsp-socket'))
 run('socket响应',['@rsp-socket'],2,timeout=.7)
 (root/'rsp-link').symlink_to(root/'valid.rsp');run('合法文件链接响应',['@rsp-link'],1,lambda v:v['result']['left']=='diffline' and v['result']['right']=='other')
print(json.dumps(dict(passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows)),ensure_ascii=False));raise SystemExit(0 if a.diagnose else int(any(not x['passed'] for x in rows)))
