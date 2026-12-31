"""Diffline实际AOT全部当前帮助示例、两日常任务、输入身份/严格字节/恢复与长输出。"""
import argparse,base64,hashlib,json,os,subprocess,sys
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--fixtures',required=True,type=Path);p.add_argument('--report',required=True,type=Path);a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[];completed=False;unexpected=None
env={key:os.environ[key] for key in ['PATH','PATHEXT','SystemRoot','WINDIR','TEMP','TMP'] if key in os.environ};env.update(NO_COLOR='1',HOME=str(root),USERPROFILE=str(root))
def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=completed,unexpected_failure=unexpected,records=rows,passed=sum(row['passed'] for row in rows),failed=sum(not row['passed'] for row in rows)),ensure_ascii=False,indent=2),encoding='utf-8')
def failure(kind,error,trace):
 global unexpected
 unexpected=dict(type=kind.__name__,reason=str(error));save();sys.__excepthook__(kind,error,trace)
sys.excepthook=failure
def put(name,data):
 file=root/name;file.parent.mkdir(parents=True,exist_ok=True);file.write_bytes(data.encode('utf-8') if isinstance(data,str) else data);return file
before=put('before.txt','  Foo\t\tBAR  \nkeep\n');after=put('after.txt','NEW\nkeep\n');put('normalized.txt','foo bar\nkeep\n');put('bad.txt',b'\xff');put('wat','same\n');put('right.txt','same\n')
for name in ['--man','@literal.txt','man','completion','--ignore-case','--json=wat']:put(name,'same\n')
def record(name,args,result,expected,check,channels='stdout',json_output=None):
 row=dict(name=name,args=args,exit=result.returncode,stdout_base64=base64.b64encode(result.stdout).decode(),stderr_base64=base64.b64encode(result.stderr).decode(),passed=False);rows.append(row)
 try:
  text=result.stdout.decode('utf-8','strict');error=result.stderr.decode('utf-8','strict')
  machine=('--json' in args or any(value.startswith('--json=') and value!='--json=false' for value in args)) if json_output is None else json_output
  value=json.loads(text) if machine and channels!='stderr' else text
  if machine and channels!='stderr':assert value['tool']=='diffline' and value['version']=='0.6.8' and value['command']=='diffline' and set(value)=={'tool','version','command','ok','result','error'}
  row['passed']=result.returncode==expected and not (result.stderr if channels=='stdout' else result.stdout if channels=='stderr' else b'') and not result.stdout.startswith(b'\xef\xbb\xbf') and not result.stderr.startswith(b'\xef\xbb\xbf') and bool(check(value,error))
 except (ValueError,TypeError,KeyError,AssertionError) as error:row['failure']=repr(error)
 save();return result

def run(name,args,expected=0,check=lambda value,error:True,data=None,channels='stdout',json_output=None):
 result=subprocess.run([str(exe),*args],input=data,capture_output=True,cwd=root,env=env,timeout=15);return record(name,args,result,expected,check,channels,json_output)
def same(value,error):return value['ok'] and value['result']['identical'] and value['error'] is None and value['result']['added']==value['result']['deleted']==value['result']['changed']==0 and value['result']['first_line'] is None
run('根帮助任务语言',['-h'],check=lambda v,e:v.startswith('比较两个文本') and '0表示相同，1表示有差异' in v and '查看版本' in v and 'envelope' not in v and '退出码:' not in v)
run('根例1相同',['before.txt','before.txt'],check=lambda v,e:'identical  true' in v)
run('根例2差异JSON',['--json','before.txt','after.txt'],1,check=lambda v,e:not v['ok'] and v['result']['changed']==1 and v['result']['first_line']==1 and v['error']['code']=='different')
run('根例3组合预处理',['--ignore-space','--collapse-space','--ignore-case','before.txt','normalized.txt'],check=lambda v,e:'identical  true' in v)
run('根例4左stdin',['-','after.txt'],data=after.read_bytes(),check=lambda v,e:'identical  true' in v)
run('根例5右stdin',['before.txt','-'],data=before.read_bytes(),check=lambda v,e:'identical  true' in v)
run('根例6差异明细',['-v','before.txt','after.txt'],1,check=lambda v,e:v.startswith('change left=1 right=1\n'))
special='中文\u202e.txt' if os.name=='nt' else '中文\n\t\x1b[31m\\n\u202e.txt'
escaped=r'中文\u202e.txt' if os.name=='nt' else r'中文\n\t\x1b[31m\\n\u202e.txt'
put(special,b'old\nkeep\n')
for side,pair in [('left',[special,'after.txt']),('right',['after.txt',special])]:
 run('路径摘要-'+side,pair,1,check=lambda v,e:v.count('\n')==7 and side.ljust(10)+' '+escaped+'\n' in v)
 run('路径原文-'+side,['--json',*pair],1,check=lambda v,e:v['result'][side]==special and v['result']['first_line']==1 and v['result']['hunks'][0]['kind']=='change')
run('缺失路径诊断',[special+'.missing','after.txt'],4,channels='stderr',check=lambda v,e:e.count('\n')==2 and escaped+'.missing' in e)
run('根例7Bash补全',['--completion','bash'],check=lambda v,e:'complete -F _diffline_complete diffline' in v and '\r' not in v)
run('根例8完整手册',['--man'],check=lambda v,e:v.startswith('.TH DIFFLINE 1') and 'diffline 0.6.8' in v and '.SH EXIT STATUS' in v and 'io_error' in v and '\r' not in v)
run('文档元选项兼容',['--no-color','-q','-v','--man'],check=lambda v,e:v.startswith('.TH DIFFLINE'))
for name,data in [('中文非BMP','中文😀\n'.encode()),('前导BOM',b'\xef\xbb\xbf'+ '中文😀\n'.encode()),('NUL和CtrlZ',b'A\0\x1a\n'),('合法U+FFFD','�\n'.encode()),('大于16KiB',('中'*6000+'😀\n').encode()),('空输入',b'')]:
 file=put('byte-'+name+'.txt',data)
 for side in ['left','right']:run('严格字节-'+name+'-'+side,['--json',*(['-',str(file)] if side=='left' else [str(file),'-'])],data=data,check=same)
plain=put('plain.txt','x\n');run('只去唯一前导BOM',['--json','-',str(plain)],1,data=b'\xef\xbb\xbf\xef\xbb\xbfx\n',check=lambda v,e:v['error']['code']=='different')
for data in [b'\xff\n',b'\xe4\xb8',b'\xed\xa0\x80']:
 for side in ['left','right']:run('非法UTF8-'+side+'-'+data.hex(),['--json',*(['-',str(plain)] if side=='left' else [str(plain),'-'])],3,data=data,check=lambda v,e:v['result'] is None and v['error']['code']=='invalid_encoding')
line=put('换行.txt','中😀\n\nA\n');run('CRLF CR LF分行一致',['--json','-',str(line)],data='中😀\r\n\rA'.encode(),check=same)
run('物理--字面身份',['--json','--','--man','@literal.txt'],check=lambda v,e:same(v,e) and v['result']['left']=='--man' and v['result']['right']=='@literal.txt')
run('重复值不能误归属',['--json','--ignore-case','--','--ignore-case','--ignore-case'],check=lambda v,e:same(v,e) and v['result']['left']==v['result']['right']=='--ignore-case')
run('man completion不是子命令',['--json','man','completion'],check=same)
run('物理--后布尔样式文件',['--json','--','--json=wat','--json=wat'],check=same)
for option in ['--json=wat','--quiet=wat','--no-color=wat','--ignore-space=wat','--ignore-case=wat','--collapse-space=wat']:
 run('非法布尔值不成输入-'+option,['--json',option,'right.txt'],2,check=lambda v,e:v['result'] is None and v['error']['code']=='usage' and 'true或false' in v['error']['message'])
for option in ['--verbose=wat','-v=wat']:run('无值verbose不能附加文件-'+option,['--json',option,'right.txt'],2,check=lambda v,e:v['error']['code']=='usage' and '不接收取值' in v['error']['message'])
for option in ['-vv=wat','-vq=wat','-qwat','-vwat']:run('非法短选项不成输入-'+option,['--json',option,'right.txt'],2,check=lambda v,e:v['error']['code']=='usage')
for option in ['-qfalse','-vq=false','-vqfalse','-q=true']:run('合法短选项仍兼容-'+option,['--json',option,'wat','right.txt'],check=same)
put('response.txt','--json --ignore-case=true man completion');put('outer.rsp','@response.txt');put('bad-response.txt','--json=wat right.txt')
run('既有响应文件',['@response.txt'],check=same,json_output=True);run('既有嵌套响应文件',['@outer.rsp'],check=same,json_output=True)
run('响应文件非法布尔值护栏',['@bad-response.txt'],2,check=lambda v,e:v['error']['code']=='usage',json_output=True)
for args in [[],['before.txt'],['--json'],['--json','--unknown'],['--json','before.txt','after.txt','man'],['--json','-','-']]:
 machine='--json' in args;run('用法负例-'+str(args),args,2,channels='stdout' if machine else 'stderr',check=(lambda v,e:v['error']['code']=='usage') if machine else lambda v,e:'左右两个文本' in e)
for args in [['--man=false'],['--man','--man'],['--json','--man'],['--completion','fish'],['--completion','bash','before.txt'],['--man','--ignore-case'],['--completion','bash','--man']]:run('文档负例-'+str(args),args,2,channels='stderr')
run('缺少shell的恢复',['--completion'],2,channels='stderr',check=lambda v,e:'--completion后需要shell名称' in e)
# 让 CR 位于首块末尾，表情跨多字节边界，归一化连续空白时也保留空行。
prefix = 'x' * (16 * 1024 - 4)
tail = 'a' * (16 * 1024 - 3)
edge = ('\ufeff' + prefix + '\r\n' + tail + '😃\t' + ' ' * (32 * 1024) + '字\r\n\r\n末').encode()
put('edge.txt', edge)
plain = (prefix + '\n' + tail + '😃 字\n\n末\n').encode()
put('plain.txt', plain)
run('左管道跨块BOM和CRLF', ['--json', '--collapse-space', '-', 'plain.txt'], data=edge, check=same)
run('右管道与跨块文件归一化', ['--json', '--collapse-space', 'edge.txt', '-'], data=plain, check=same)
run('末尾截断不保留半份比较', ['--json', 'plain.txt', '-'], 3, data=edge[:-1],
    check=lambda v, e: v['result'] is None and v['error']['code'] == 'invalid_encoding' and "'-'" in v['error']['message'])
run('坏左编码先于右缺失',['--json','bad.txt','missing.txt'],3,check=lambda v,e:v['error']['code']=='invalid_encoding')
run('缺失左先于坏右编码',['--json','missing.txt','bad.txt'],4,check=lambda v,e:v['error']['code']=='not_found')
for side in ['left','right']:
 args=['--json',*(['-','bad.txt'] if side=='left' else ['bad.txt','-'])];child=subprocess.Popen([str(exe),*args],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,cwd=root,env=env)
 try:child.wait(timeout=2);out,err=child.communicate(timeout=2);record('坏文件不等stdin EOF-'+side,args,subprocess.CompletedProcess(child.args,child.returncode,out,err),3,lambda v,e:v['error']['code']=='invalid_encoding')
 finally:
  if child.poll() is None:child.kill();child.communicate()
run('人类错误给恢复',['before.txt','missing.txt'],4,channels='stderr',check=lambda v,e:'请确认左右文件存在' in e)
run('失败后正常恢复',['--json','before.txt','before.txt'],check=same)
left=put('长输出左侧😀.txt','\n'.join('keep'+str(i) for i in range(1800)));right=put('长输出右侧😀.txt','\n'.join(('keep' if i%2 else 'change')+str(i) for i in range(1800)))
long=run('长Unicode明细管道',['-v',str(left),str(right)],1,check=lambda v,e:'change left=1799 right=1799' in v and '长输出左侧😀.txt' in v and len(v.encode('utf-16-le'))//2>16384)
file=root/'长输出结果.txt'
with file.open('wb') as output:result=subprocess.run([str(exe),'-v',str(left),str(right)],stdout=output,stderr=subprocess.PIPE,cwd=root,env=env,timeout=15)
rows.append(dict(name='长Unicode文件与管道精确UTF8',passed=result.returncode==1 and not result.stderr and file.read_bytes()==long.stdout and '😀'.encode() in file.read_bytes()));save()
completed=True;save();print(f'{sum(row["passed"] for row in rows)}通过，{sum(not row["passed"] for row in rows)}失败');raise SystemExit(int(any(not row['passed'] for row in rows)))
