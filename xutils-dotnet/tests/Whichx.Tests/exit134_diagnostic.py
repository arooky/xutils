"""F15历史134的同条件有界诊断：普通Release/AOT、串行/并发，保留每个子进程输出。"""
import argparse,base64,concurrent.futures,hashlib,json,os,socket,subprocess,time
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--release',required=True);p.add_argument('--aot',required=True);p.add_argument('--out',required=True);p.add_argument('--rounds',type=int,default=4);a=p.parse_args()
if os.name=='nt':p.error('需要Linux普通用户原平台')
if os.getuid()==0:p.error('权限用例禁止root代替普通用户')
root=Path(a.out).resolve();root.mkdir(parents=True,exist_ok=False);bin=root/'bin';bin.mkdir();tool=bin/'tool';tool.write_text('只读合成候选，不得执行',encoding='utf-8');tool.chmod(0o755)
regular=root/'env.json';regular.write_text(json.dumps({'path':str(bin)}),encoding='utf-8');link=root/'env-link';link.symlink_to(regular.name)
fifo=root/'env-fifo';os.mkfifo(fifo);(root/'fifo-link').symlink_to(fifo.name);(root/'device-link').symlink_to('/dev/null');sock=socket.socket(socket.AF_UNIX);sock.bind(str(root/'env-socket'));(root/'socket-link').symlink_to('env-socket');bad=root/'invalid.json';bad.write_bytes(b'\xff')
cases=[(regular,0,None),(link,0,None),(fifo,3,'invalid_env_file'),(root/'fifo-link',3,'invalid_env_file'),(Path('/dev/null'),3,'invalid_env_file'),(root/'device-link',3,'invalid_env_file'),(root/'env-socket',3,'invalid_env_file'),(root/'socket-link',3,'invalid_env_file'),(bad,3,'invalid_env_file')]
env={**os.environ,'PATH':str(bin),'PATHEXT':'.EXE','NO_COLOR':'1','DOTNET_DbgEnableMiniDump':'1','DOTNET_DbgMiniDumpType':'1','DOTNET_DbgMiniDumpName':str(root/'crash-%p.dmp')};rows=[]
artifacts={name:dict(path=str(Path(path).resolve()),sha256=hashlib.sha256(Path(path).read_bytes()).hexdigest()) for name,path in [('release',a.release),('aot',a.aot)]}
def run(job):
 flavour,mode,iteration,index,command=job;target,expected,error=cases[index];cmd=[artifacts[flavour]['path'],*(['resolve','tool'] if command=='resolve' else ['path']),'--env',str(target),'--json'];start=time.monotonic();row=dict(flavour=flavour,mode=mode,iteration=iteration,command=cmd,expected=expected,passed=False)
 try:
  child=subprocess.run(cmd,env=env,cwd=root,capture_output=True,timeout=10);row.update(exit_code=child.returncode,conventional_exit=128-child.returncode if child.returncode<0 else child.returncode,stdout_base64=base64.b64encode(child.stdout).decode(),stderr_base64=base64.b64encode(child.stderr).decode(),stdout=child.stdout.decode('utf-8'),stderr=child.stderr.decode('utf-8'))
  assert child.returncode==expected,(child.returncode,expected);assert not child.stderr;obj=json.loads(child.stdout)
  assert obj['command']==command and obj['tool']=='whichx' and obj['version']=='0.7.7'
  if error:assert obj['error']['code']==error and obj['ok'] is False
  else:
   assert obj['ok'] is True
   if command=='resolve':assert obj['result']['selected']==str(tool)
  row['passed']=True
 except Exception as exc:row['error']=repr(exc)
 row['seconds']=time.monotonic()-start;return row
try:
 for mode in ['serial','parallel']:
  jobs=[(flavour,mode,iteration,index,command) for flavour in artifacts for iteration in range(a.rounds) for index in range(len(cases)) for command in ['resolve','path']]
  if mode=='serial':rows.extend(map(run,jobs))
  else:
   with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:rows.extend(pool.map(run,jobs))
finally:sock.close()
summary=dict(platform='linux-x64',uid=os.getuid(),artifacts=artifacts,rounds=a.rounds,workers=4,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),exit134=sum(r.get('conventional_exit')==134 for r in rows),cases=rows,conclusion='当前同条件回归未复现不等于找到历史根因；原始TRX无子进程stderr，根因保持未知。')
(root/'summary.json').write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps({k:summary[k] for k in ['platform','uid','passed','failed','exit134','conclusion']},ensure_ascii=False));raise SystemExit(1 if summary['failed'] else 0)
