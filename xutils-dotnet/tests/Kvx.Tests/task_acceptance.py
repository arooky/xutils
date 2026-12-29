"""Kvx真实产物任务、严格输入输出及秘密/响应边界；每例保留原始双流。"""
import argparse,base64,hashlib,json,os,subprocess,shlex
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable',type=Path);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--report',type=Path,required=True);p.add_argument('--diagnose',action='store_true');a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[]
env={**os.environ,'NO_COLOR':'1'}
for name,text in {'app.env':'DB_HOST=中文😀\nPASSWORD=合成秘密不得默认输出\n','app.ini':'[database]\nhost=中文😀\n','app.toml':'[database]\nhost="中文😀"\n','app.yaml':'database:\n  connection:\n    host: 中文😀\n','dev.env':'A=1\n','prod.env':'A=2\n','left.toml':'A="1"\n','right.toml':'A="2"\n','left.yaml':'A: one\n','right.yml':'A: two\n','right.env':'A=2\n','left.env':'A=1\n','kvx':'NAME=同名首文件\n','kvx.exe':'NAME=同名exe\n','@literal':'NAME=字面响应名\n','--json':'NAME=字面选项名\n','bad.yaml':'a: &anchor 合成秘密不得出现在错误\nb: *anchor\n','bad.env':'没有等号\n','args.rsp':'get --section database app.ini host\n','nested.rsp':'@args.rsp\n','cycle.rsp':'@cycle.rsp\n','section.rsp':'database\n','invalid-bool.rsp':'--json=app.env\n','invalid-section.rsp':'--section=--json=not-a-flag app.ini host\n','preview.env':'NAME='+('中'*23)+'😀结束\n'}.items():(root/name).write_text(text,encoding='utf-8')
(root/'badbytes.env').write_bytes(b'NAME=\xff\n');(root/'bom.env').write_bytes(b'\xef\xbb\xbfNAME=ok\n')
def call(name,args,code=0,check=lambda p:True,data=b''):
 try:
  c=subprocess.run([str(exe),*args],cwd=root,input=data,capture_output=True,env=env,timeout=8)
  valid=c.returncode==code and check(c);row=dict(name=name,argv=args,exit=c.returncode,expected_exit=code,stdout_base64=base64.b64encode(c.stdout).decode(),stderr_base64=base64.b64encode(c.stderr).decode(),passed=bool(valid))
 except Exception as e:row=dict(name=name,argv=args,passed=False,error=repr(e))
 rows.append(row)
def value(expected):return lambda c:json.loads(c.stdout)['result']['value']==expected and not c.stderr
def error(expected):return lambda c:json.loads(c.stdout)['error']['code']==expected and json.loads(c.stdout)['result'] is None and not c.stderr
# 每份实际帮助的所有示例在同一合成目录执行，管道/重定向由测试捕获代替。
(root/'.env.example').write_text('PORT=\n',encoding='utf-8')
(root/'.env').write_text('PORT=8080\n',encoding='utf-8')
(root/'rules.json').write_text('{"required":["PORT"],"types":{"PORT":"integer"}}',encoding='utf-8')
(root/'bad-rules.json').write_text('{"required":[],"required":["kvx-fixture"]}',encoding='utf-8')
call('规则类型检查',['check','--rules','rules.json','-','--json'],1,lambda c:json.loads(c.stdout)['result']['type_mismatches']==[{'key':'PORT','expected_type':'integer'}] and b'kvx-fixture' not in c.stdout and not c.stderr,b'PORT=kvx-fixture\n')
call('规则错误脱敏',['check','--rules','bad-rules.json','missing.env','--json'],3,lambda c:error('invalid_rules')(c) and b'kvx-fixture' not in c.stdout)
for command in ['', 'inspect','get','diff','check','completion','man']:
 args=([command] if command else [])+['-h'];c=subprocess.run([str(exe),*args],cwd=root,capture_output=True,env=env,timeout=8)
 rows.append(dict(name='帮助-'+(command or 'root'),passed=c.returncode==0 and not c.stderr and '示例:' in c.stdout.decode('utf-8'),stdout_base64=base64.b64encode(c.stdout).decode()))
 for index,line in enumerate(c.stdout.decode('utf-8').splitlines()):
  if not line.strip().startswith('kvx '):continue
  if line.strip().startswith(('kvx <','kvx inspect [','kvx get [','kvx diff [','kvx check [','kvx completion <')):continue
  # 用法中的kvx man与示例相同，重复执行安全。
  text=line.strip().split('#')[0].strip().split('>')[0].split('|')[0].strip();tokens=shlex.split(text)[1:]
  call(f'例子-{command}-{index}',tokens,1 if 'diff' in tokens and '--keys-only' not in tokens else 0,data=b'A=2\n' if 'diff' in tokens and tokens[-1]=='-' else b'A=1\n')
call('version',['-V'],check=lambda c:c.stdout.decode().strip()=='kvx 0.12.0')
def key_result(c):
 result=json.loads(c.stdout)
 return not c.stderr and result['ok'] is False and result['error']['code']=='not_identical' and result['result']==dict(keys_only=True,identical=False,only_left=['B'],only_right=[],duplicates=[dict(key='A',left_count=2,right_count=1)])
synthetic=b'A=kvx-fixture-alpha\nA=kvx-fixture-beta\nB=kvx-fixture-gamma\n'
call('只比较键机器轨',['diff','--keys-only','-v','--json','-','prod.env'],1,lambda c:key_result(c) and b'kvx-fixture' not in c.stdout,synthetic)
call('只比较键人类轨',['diff','--keys-only','-v','-','prod.env'],1,lambda c:not c.stderr and b'kvx-fixture' not in c.stdout and '重复键' in c.stdout.decode(),synthetic)
call('只比较键错误',['diff','--keys-only','-v','--format','yaml','--json','bad.yaml','missing.yml'],3,lambda c:error('invalid_line')(c) and '合成秘密' not in c.stdout.decode())
call('只比较键显式冲突',['--reveal','--json','diff','--keys-only','missing.env','-'],2,error('usage'))
def check_failure(c):
 report=json.loads(c.stdout)
 return not c.stderr and b'kvx-fixture' not in c.stdout and report['command']=='check' and report['error']['code']=='check_failed' and report['result']==dict(valid=False,missing=['PORT'],empty=[],type_mismatches=[],extra=['A','B'],duplicates=[dict(key='A',template_count=0,actual_count=2)])
call('模板检查缺失多余重复',['check','--json','-v','--template','.env.example','--reject-extra','-'],1,check_failure,synthetic)
call('模板检查类型',['check','--template','.env.example','--type','PORT:integer','-'],1,lambda c:b'kvx-fixture' not in c.stdout and not c.stderr and '类型不符' in c.stdout.decode(),b'PORT=kvx-fixture-opaque\n')
call('模板检查空值',['check','--template','.env.example','--non-empty','--json','-'],1,lambda c:json.loads(c.stdout)['result']['empty']==['PORT'] and not c.stderr,b'PORT=\n')
call('模板检查错误',['check','--template','bad.yaml','--json','--format','yaml','missing.yml'],3,lambda c:error('invalid_line')(c) and '合成秘密' not in c.stdout.decode())
call('模板检查冲突',['--reveal','--json','check','--template','missing.env','-'],2,error('usage'))
call('根名不是隐式可执行名',['kvx','inspect','app.env'],2)
call('同名文件',['--json','get','kvx','NAME'],check=value('同名首文件'))
call('同名exe',['get','--json','kvx.exe','NAME'],check=value('同名exe'))
call('字面at',['--json','get','--','@literal','NAME'],check=value('字面响应名'))
call('字面flag',['--json','get','--','--json','NAME'],check=value('字面选项名'))
call('format前置',['--format','toml','--json','get','app.toml','database.host'],check=value('中文😀'))
call('format后置',['get','app.toml','database.host','--format','toml','--json'],check=value('中文😀'))
call('响应子命令',['--json','@nested.rsp'],check=value('中文😀'))
call('响应跨取值',['get','--section','@section.rsp','app.ini','host','--json'],check=value('中文😀'))
call('非法section附加值保身份',['get','@invalid-section.rsp','--json'],3,check=error('invalid_section'))
call('非法bool不能变文件',['inspect','@invalid-bool.rsp'],2)
call('循环响应',['inspect','@cycle.rsp'],2)
call('未知flag',['inspect','--nonesuch','app.env'],2)
call('坏字节文件',['--json','inspect','badbytes.env'],3,error('invalid_encoding'))
call('坏字节stdin',['--json','inspect','-'],3,error('invalid_encoding'),b'NAME=\xff\n')
call('BOM文件',['--json','get','bom.env','NAME'],0,value('ok'))
call('BOMstdin',['--json','get','-','NAME'],0,value('ok'),b'\xef\xbb\xbfNAME=ok\n')
call('长Unicode',['--json','get','-','NAME'],0,value('中'*1535+'😀'),('NAME='+'中'*1535+'😀\n').encode())
call('auto拒stdin',['--format','auto','inspect','-'],2)
call('auto跨格式',['--format','auto','diff','app.toml','app.yaml'],2)
call('左错优先',['--json','diff','bad.env','missing.env'],3,error('invalid_line'))
call('双stdin',['--json','diff','-','-'],2,error('usage'))
call('缺键',['--json','get','app.env','NO_SUCH'],1,lambda c:not json.loads(c.stdout)['result']['exists'])
call('默认秘密隐藏',['inspect','app.env'],0,lambda c:'合成秘密' not in c.stdout.decode())
call('verbose仅显示元数据',['inspect','-v','app.env'],0,lambda c:'合成秘密' not in c.stdout.decode() and '出现 1 次' in c.stdout.decode() and '中文' not in c.stdout.decode())
call('显式reveal',['inspect','--reveal','app.env'],0,lambda c:'合成秘密' in c.stdout.decode())
call('显式get秘密',['get','-q','app.env','PASSWORD'],0,lambda c:c.stdout.decode().strip()=='合成秘密不得默认输出')
call('YAML错误不泄漏',['--json','inspect','--format','yaml','bad.yaml'],3,lambda c:'合成秘密' not in c.stdout.decode() and json.loads(c.stdout)['error']['code']=='invalid_line')
call('代理对完整显示',['inspect','--reveal','preview.env'],0,lambda c:'\ufffd' not in c.stdout.decode() and '中'*23+'😀结束' in c.stdout.decode())
for shell in ['bash','pwsh','zsh']:call('补全-'+shell,['completion',shell],0,lambda c:bool(c.stdout) and not c.stderr)
call('工件拒JSON',['--json','man'],2)
# 真实输出断管：失败必须有界，不能以ConsoleStream忽略错误的0通过。
for name,args,channel in [('stdout断管',['inspect','app.env'],'stdout'),('stderr断管',['inspect','missing.env'],'stderr')]:
 c=subprocess.Popen([str(exe),*args],cwd=root,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env=env)
 getattr(c,channel).close();other=getattr(c,'stderr' if channel=='stdout' else 'stdout');data=other.read();rc=c.wait(timeout=8)
 rows.append(dict(name=name,exit=rc,other_base64=base64.b64encode(data).decode(),passed=rc==1))
report=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows),diagnose=a.diagnose)
a.report.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps({k:report[k] for k in ['passed','failed','sha256']}));raise SystemExit(0 if a.diagnose else int(report['failed']!=0))
