"""用实际发布文件验收两项日常任务、全部帮助示例及输入保全。"""
import argparse,hashlib,json,subprocess,tempfile
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--executable',type=Path,required=True);p.add_argument('--repo',type=Path,required=True);p.add_argument('--out',type=Path,required=True);a=p.parse_args()
exe=a.executable.resolve();repo=a.repo.resolve();records=[]
def call(label,args,code=0,data=b'',cwd=repo):
 r=subprocess.run([str(exe),*map(str,args)],cwd=cwd,input=data,capture_output=True,timeout=10)
 row=dict(task=label,argv=list(map(str,args)),exit=r.returncode,stdout=r.stdout.decode('utf-8'),stderr=r.stderr.decode('utf-8'),passed=r.returncode==code);records.append(row)
 assert row['passed'],row
 return row
completed=False
try:
 with tempfile.TemporaryDirectory(prefix='headx-parent-tasks-') as temp:
  root=Path(temp);text=root/'中文 space $name.txt';body='一行普通文本\n'.encode();text.write_bytes(body);empty=root/'empty';empty.write_bytes(b'')
  before={p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in root.iterdir()}
  r=call('任务一：直接查看Unicode文件',[text]);assert 'text' in r['stdout'] and not r['stderr']
  r=call('任务一：quiet只返回类型',['-q',text]);assert r['stdout'].strip()=='text' and not r['stderr']
  r=call('任务一：有限头部预览',['--json','--hex','8',text]);f=json.loads(r['stdout'])['result']['files'][0];assert f['hex']==body[:8].hex() and f['size']==len(body)
  r=call('任务一：显式stdin',['--json','-'],data=body);f=json.loads(r['stdout'])['result']['files'][0];assert f['kind']=='text' and f['size'] is None and f['modified'] is None
  r=call('任务一：空文件与空stdin区别',['--json',empty,'-']);f=json.loads(r['stdout'])['result']['files'];assert f[0]['size']==0 and f[1]['size'] is None
  r=call('任务一：缺失项后继续',['--json',root/'missing',text],4);f=json.loads(r['stdout'])['result']['files'];assert len(f)==2 and not f[0]['ok'] and f[1]['ok']
  call('任务一：拒绝目录',['--json',root],3)
  call('任务一：错误后正确重试',['-q',text])
  fixtures=repo/'samples/fixtures/binary'
  r=call('任务二：ZIP条目',['--entries','--json',fixtures/'two-entries.zip']);assert json.loads(r['stdout'])['result']['files'][0]['zip']['entries']==['hello.txt','docs/readme.md']
  r=call('任务二：PNG块',['--chunks','--json',fixtures/'minimal.png']);assert 'IDAT' in r['stdout'] and 'IEND' in r['stdout']
  r=call('任务二：WASM节和名称',['--sections','--custom-names','--json',fixtures/'sections.wasm']);f=json.loads(r['stdout'])['result']['files'][0];assert [s['id'] for s in f['wasm']['sections']]==[1,0,2] and f['wasm']['sections'][1]['name']=='a'
  call('任务二：错误格式明确失败',['--pe',text],3)
  call('任务二：遗漏依赖选项明确失败',['--custom-names',fixtures/'sections.wasm'],2)
  assert before=={p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in root.iterdir()},'查看操作改变了输入'
  (root/'paths.bin').write_bytes(b'demo.zip\0')
  for source,dest in [('two-entries.zip','demo.zip'),('minimal.png','image.png'),('sections.wasm','module.wasm')]:
   (root/dest).write_bytes((fixtures/source).read_bytes())
  for args,expected in [(['--files0-from','paths.bin','--json'],'zip'),(['demo.zip'],'zip'),(['--entries','demo.zip'],'hello.txt'),(['--entries','--diagnose','demo.zip'],'complete'),(['--json','demo.zip'],'zip'),(['--chunks','image.png'],'IDAT'),(['--sections','--custom-names','module.wasm'],'a')]:
   r=call('离仓帮助示例',args,cwd=root);assert expected in r['stdout'] and not r['stderr']
 for args in [[],['completion'],['man']]:
  r=call('帮助用途与实例',[*args,'--help']);assert '示例' in r['stdout'] and r['stdout'].count('headx ')>=2
 for args in [
  ['samples/fixtures/tree/docs/README.md'],['--json','samples/fixtures/tree/src/main.cpp'],
  ['--entries','samples/fixtures/binary/two-entries.zip'],['--chunks','samples/fixtures/binary/minimal.png'],
  ['--sections','--custom-names','samples/fixtures/binary/sections.wasm'],
  ['completion','bash'],['completion','pwsh'],['man'],['--no-color','man']]:
  r=call('帮助示例实际执行',args);assert r['stdout'] and not r['stderr']
 completed=True
finally:
 result=dict(completed=completed,executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=records,calls=len(records),scope='两项任务与全部根/completion/man帮助示例；不代表所有格式完整安全证明')
 with a.out.open('x',encoding='utf-8') as f:json.dump(result,f,ensure_ascii=False,indent=2)
print(json.dumps(dict(calls=len(records),sha256=result['sha256'],passed=True)))
