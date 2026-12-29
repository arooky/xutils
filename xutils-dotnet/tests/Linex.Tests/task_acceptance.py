"""Linex实际AOT的当前全部帮助例子、两任务、严格输入、恢复与标准流失败；仅合成夹具。"""
import argparse,base64,hashlib,json,os,subprocess,sys
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--report',type=Path,required=True);a=p.parse_args()
exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[];completed=False;unexpected=None
env={key:os.environ[key] for key in ['PATH','PATHEXT','SystemRoot','WINDIR','TEMP','TMP'] if key in os.environ};env.update(NO_COLOR='1',HOME=str(root),USERPROFILE=str(root))
def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=completed,unexpected_failure=unexpected,records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows)),ensure_ascii=False,indent=2),encoding='utf-8')
def failure(kind,error,trace):
 global unexpected
 unexpected=dict(type=kind.__name__,reason=str(error));save();sys.__excepthook__(kind,error,trace)
sys.excepthook=failure
for name,data in [('notes.txt',b'a'*81+b'\n\nx\n'),('a.txt','一\n\n'.encode()),('b.txt',b'abc\n'),('src/a.cs',b'x\n'),('src/b.md',b'yy\n'),('src/c.txt',b'z\n'),('man',b'm\n'),('completion',b'c\n'),('--man',b'dash\n'),('@literal.txt',b'plain\n')]:
 file=root/name;file.parent.mkdir(parents=True,exist_ok=True);file.write_bytes(data)

def run(name,args,expected=0,check=lambda v,e:True,data=None,cwd=root,channels='stdout'):
 r=subprocess.run([str(exe),*args],input=data,capture_output=True,cwd=cwd,env=env,timeout=15)
 row=dict(name=name,args=args,exit=r.returncode,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode(),passed=False);rows.append(row)
 try:
  text=r.stdout.decode('utf-8','strict');error=r.stderr.decode('utf-8','strict');value=json.loads(text) if '--json' in args and channels != 'stderr' else text
  row['passed']=r.returncode==expected and not (r.stderr if channels=='stdout' else r.stdout if channels=='stderr' else b'') and not r.stdout.startswith(b'\xef\xbb\xbf') and not r.stderr.startswith(b'\xef\xbb\xbf') and bool(check(value,error))
 except (ValueError,KeyError,TypeError,UnicodeError) as error:row['failure']=repr(error)
 save();return r

def stat(files,lines,longest=None):return lambda v,e:v['version']=='0.8.1' and v['result']['files']==files and v['result']['lines']==lines and (longest is None or v['result']['longest']==longest)
for name,text in [('linex','首文件\n\n标识最长\n'),('linex.exe','另一文件\n第二行\n')]:
 (root/name).write_text(text,encoding='utf-8')
run('首linex路径混合stdin',['linex','-','--json'],data=b'stdin\nsecond\n',check=stat(2,5))
run('首linex.exe路径混合普通文件',['linex.exe','b.txt','--json'],check=stat(2,3))
run('同名路径不能绕过文档互斥',['linex','--man'],2,channels='stderr',check=lambda v,e:'单独使用' in e)
run('同名路径帮助短路',['linex','--help'],check=lambda v,e:'示例' in v)
for name,text in [('cycle.rsp','@cycle.rsp\n'),('cycle-a.rsp','@cycle-b.rsp\n'),('cycle-b.rsp','@cycle-a.rsp\n'),('outer.rsp',' # 注释\n--json\n@inner.rsp\n'),('inner.rsp','"a.txt"\n"b.txt"\n')]:
 (root/name).write_text(text,encoding='utf-8-sig')
for name in ['cycle.rsp','cycle-a.rsp']:
 run('响应循环-'+name,['@'+name,'--json'],2,check=lambda v,e:v['error']['code']=='usage' and '循环引用' in v['error']['message'])
run('响应文件嵌套BOM和引号',['@outer.rsp','--json'],check=stat(2,3))
run('响应文件目录拒绝',['@src','--json'],2,check=lambda v,e:v['error']['code']=='usage')
run('响应文件缺失拒绝',['@missing.rsp','--json'],2,check=lambda v,e:v['error']['code']=='usage')
if os.name=='posix':
 import socket
 os.mkfifo(root/'fifo.rsp')
 run('响应FIFO不阻塞',['@fifo.rsp','--json'],2,check=lambda v,e:v['error']['code']=='usage')
 with socket.socket(socket.AF_UNIX) as sock:
  sock.bind(str(root/'socket.rsp'))
  run('响应socket不阻塞',['@socket.rsp','--json'],2,check=lambda v,e:v['error']['code']=='usage')
 (root/'link.rsp').symlink_to(root/'outer.rsp')
 run('合法响应文件链接保持兼容',['@link.rsp','--json'],check=stat(2,3))
run('根帮助任务语言',['-h'],check=lambda v,e:v.startswith('统计文本行数、查找超长行，并汇总文件或目录。') and 'envelope' not in v and '退出码:' not in v and '互斥' in v and '查看版本' in v)
(root/'paths.bin').write_bytes(b'a.txt\0b.txt\0./a.txt\0')
run('路径清单文件',['--files0-from','paths.bin','--json'],check=stat(2,3,3))
run('路径清单管道',['--files0-from','-','--json'],data=b'a.txt\0b.txt\0',check=stat(2,3,3))
run('清单截断',['--files0-from','-','--json'],3,data=b'a.txt',check=lambda v,e:v['error']['code']=='invalid_path')
run('清单坏编码',['--files0-from','-','--json'],3,data=b'\xff\0',check=lambda v,e:v['error']['code']=='invalid_encoding')
run('根例1文件统计',['notes.txt'],check=lambda v,e:'lines      3' in v and 'longest    81' in v)
run('根例定位最长行',['-v','notes.txt'],check=lambda v,e:'longest_at notes.txt:1' in v)
run('混合标量与未换行末行',['--json','--longer-than','3','-'],data='A中😀\r\n中😀e\u0301'.encode(),
    check=lambda v,e:v['result']['longest_at']==dict(path='-',line=2,length=4) and v['result']['hits']==[v['result']['longest_at']])
run('零行无位置',['--json','-'],data=b'',check=lambda v,e:v['result']['longest_at'] is None)
run('根例2多文件JSON',['--json','a.txt','b.txt'],check=stat(2,3,3))
run('根例3目录扩展名',['--extensions','cs,md','src/'],check=lambda v,e:'files      2' in v and 'lines      2' in v)
run('根例4超长行',['--longer-than','80','notes.txt'],check=lambda v,e:v.replace('\r\n','\n')=='notes.txt:1 81\n')
run('根例5直方图',['--histogram','notes.txt'],check=lambda v,e:'0-40' in v and '81-120' in v)
run('根例6stdin量度',['--text-metrics','-'],data='中文😀\n'.encode(),check=lambda v,e:'bytes      11' in v and 'scalars    4' in v and 'longest    3' in v)
run('根例7生成Bash补全',['--completion','bash'],check=lambda v,e:'complete -F _linex_complete linex' in v)
run('根例8完整手册',['--man'],check=lambda v,e:'.TH LINEX 1' in v and '.SH EXIT STATUS' in v)
for args in [['completion','bash'],['--completion','pwsh'],['man'],['--man']]:run('子帮助例子-'+' '.join(args),args)
for command in ['completion','man']:
 run('子帮助-'+command,[command,'-h'],check=lambda v,e:v.count('  linex ')>=3 and '退出码:' not in v and '查看版本' in v)
run('默认目录保持非stdin',['--json'],cwd=root/'src',check=stat(3,3,2),data=b'\xff')
run('重复扩展名及显式文件不过滤',['--json','-e','cs','-e','md','src','src/c.txt'],check=stat(3,3))
run('重叠路径去重',['--json','src','src/a.cs','src'],check=stat(3,3))
run('重复stdin只计一次',['--json','-','-'],data=b'x\n',check=stat(1,1,1))
run('stdin不受扩展名过滤',['--json','-e','cs','-'],data=b'raw\n',check=stat(1,1,3))
run('Unicode标量和CRLF',['--json','--text-metrics','-'],data='中😀\r\n\rA'.encode(),check=lambda v,e:v['result']['lines']==3 and v['result']['longest']==2 and v['result']['metrics']==dict(bytes=11,scalars=6,words=2))
run('唯一前导BOM',['--json','--text-metrics','-'],data=b'\xef\xbb\xbfA\n',check=lambda v,e:v['result']['metrics']==dict(bytes=5,scalars=2,words=1))
run('显式stdin NUL和CtrlZ保真',['--json','--text-metrics','-'],data=b'A\0\x1a\n',check=lambda v,e:v['result']['longest']==3 and v['result']['metrics']==dict(bytes=4,scalars=4,words=1))
run('合法U+FFFD仍允许',['--json','--text-metrics','-'],data='�\n'.encode(),check=lambda v,e:v['result']['metrics']['bytes']==4 and v['result']['longest']==1)
run('坏UTF8字节拒绝',['--json','-'],3,data=b'\xff\n',check=lambda v,e:v['error']['code']=='invalid_encoding')
run('大于16KiB输入字节精确',['--json','--text-metrics','-'],data=('中'*6000+'😀\n').encode(),check=lambda v,e:v['result']['longest']==6001 and v['result']['metrics']==dict(bytes=18005,scalars=6002,words=1))
run('物理--保留@和减号同名文件',['--json','--','--man','man','completion','@literal.txt'],check=stat(4,4))
run('物理--前未知选项仍拒绝',['--json','--unknown','--','--man'],2,check=lambda v,e:v['error']['code']=='usage')
for args,code in [(['--json','--longer-than'],2),(['--json','--text-metrics','--histogram','-'],2),(['--json','--histogram','--longer-than','1','-'],2),(['--json','--longer-than=-1','notes.txt'],3),(['--json','missing.txt'],4)]:
 run('统计负例-'+' '.join(args),args,code,check=lambda v,e:not v['ok'])
for args in [['--man=false'],['--man','--man'],['--json','--man'],['--completion','fish'],['--completion','bash','--text-metrics']]:run('文档负例-'+' '.join(args),args,2,channels='stderr')
partial=root/'partial';partial.mkdir();(partial/'正常中文.txt').write_text('一行\n',encoding='utf-8');(partial/'坏编码中文.txt').write_bytes(b'\xff');(partial/'二进制.bin').write_bytes(b'A\0\n')
run('人类部分失败明确诊断',[str(partial)],1,channels='both',check=lambda v,e:'files      1' in v and '坏编码中文.txt' in e and '二进制.bin' in e and '部分文件未统计' in e)
run('JSON部分失败同源且stderr空',['--json',str(partial)],1,check=lambda v,e:v['error']['code']=='partial_failure' and len(v['result']['errors'])==2 and v['result']['files']==1)
run('显式NUL文件仍计入',['--json',str(partial/'二进制.bin')],check=stat(1,1,2))
folder=root/'names'/'nested';folder.mkdir(parents=True)
valid=folder/'x\ufffd.txt';valid.write_bytes(b'valid\n')
args=['--json',str(folder.parent)]
run('合法U+FFFD文件名保真',args,check=lambda v,e:v['ok'] and v['result']['items'][0]['path']==str(valid) and not v['result']['errors'])
if sys.platform=='linux':
 raw=folder/os.fsdecode(b'x\xff.txt')
 raw.write_bytes(b'raw\nsecond\n')
 try:
  def invalid_name(files):
   def check(v,e):
    result=v['result'];errors=result['errors']
    return (not v['ok'] and v['error']['code']=='partial_failure' and
            result['files']==result['lines']==files and
            [item['path'] for item in result['items']]==([str(valid)] if files else []) and
            len(errors)==1 and errors[0]['code']=='invalid_encoding' and errors[0]['path']==str(folder) and
            'UTF-8' in errors[0]['message'] and '\ufffd' not in errors[0]['message'])
   return check
  run('非UTF8与合法名碰撞保留可读文件',args,1,check=invalid_name(1))
  run('扩展名筛选前识别非UTF8名称',['-e','cs',*args],1,check=invalid_name(0))
  run('文本指出坏名称所在目录',[str(folder.parent)],1,channels='both',
      check=lambda v,e:'files      1' in v and str(folder) in e and 'UTF-8' in e)
  valid.unlink()
  run('仅有非UTF8名称也报告部分失败',args,1,check=invalid_name(0))
 finally:
  raw.unlink()
run('人类具体缺值恢复',['--longer-than'],2,channels='stderr',check=lambda v,e:'非负整数' in e)
run('失败后恢复正常查询',['--json','notes.txt'],check=stat(1,3,81))
# 长Unicode输出跨16Ki UTF16块；pipe/file精确字节证明，不以屏幕缓冲API替代非BMP断言。
many=root/'many';many.mkdir()
for index in range(420):(many/f'文😀-{index:04d}.txt').write_text('一行\n',encoding='utf-8')
long=run('长Unicode verbose管道',['-v','many'],check=lambda v,e:'文😀-0000.txt' in v and '文😀-0419.txt' in v and len(v.encode('utf-16-le'))//2>16384)
file=root/'长输出.txt'
with file.open('wb') as output:r=subprocess.run([str(exe),'-v','many'],stdout=output,stderr=subprocess.PIPE,stdin=subprocess.DEVNULL,cwd=root,env=env,timeout=15)
rows.append(dict(name='长Unicode文件与pipe精确字节',passed=r.returncode==0 and not r.stderr and file.read_bytes()==long.stdout and '😀'.encode() in file.read_bytes()));save()
for channel in ['stdout','stderr']:
 read,write=os.pipe();os.close(read)
 try:child=subprocess.Popen([str(exe),*(['--man'] if channel=='stdout' else ['--longer-than=-1','notes.txt'])],stdin=subprocess.DEVNULL,cwd=root,env=env,**{channel:write,('stderr' if channel=='stdout' else 'stdout'):subprocess.PIPE})
 finally:os.close(write)
 out,err=child.communicate(timeout=15);visible=(err if channel=='stdout' else out) or b''
 rows.append(dict(name=channel+'断管',exit=child.returncode,visible_base64=base64.b64encode(visible).decode(),passed=child.returncode==1 and b'System.' not in visible and b'Unhandled' not in visible));save()
# 只写输入句柄是真实不可读句柄；不同于空输入或在AOT启动前关闭fd0后的运行时复用。
bad_input=os.open(root/'不可读输入.txt',os.O_CREAT|os.O_TRUNC|os.O_WRONLY,0o600)
try:r=subprocess.run([str(exe),'--json','-'],stdin=bad_input,stdout=subprocess.PIPE,stderr=subprocess.PIPE,cwd=root,env=env,timeout=15)
finally:os.close(bad_input)
rows.append(dict(name='不可读stdin句柄失败',exit=r.returncode,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode(),passed=r.returncode==1 and not r.stdout and '管道或重定向' in r.stderr.decode('utf-8','strict') and b'System.' not in r.stderr));save()
with (root/'不可读输入.txt').open('wb') as bad_list:
 r=subprocess.run([str(exe),'--json','--files0-from','-'],stdin=bad_list,stdout=subprocess.PIPE,stderr=subprocess.PIPE,cwd=root,env=env,timeout=15)
rows.append(dict(name='不可读清单句柄失败',exit=r.returncode,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode(),passed=r.returncode==5 and not r.stderr and json.loads(r.stdout)['error']['code']=='permission_denied'));save()
# exec前关闭fd0可能被AOT启动复用为有效随机设备，不能据此声称Main收到无效句柄。
# 原始linux-ux-v2-tasks红证据保留；本门禁使用上面的同句柄不可读负例，不更改设备输入兼容。
if os.name=='posix':
 with open('/dev/null','rb') as empty:r=subprocess.run([str(exe),'--json','-'],stdin=empty,stdout=subprocess.PIPE,stderr=subprocess.PIPE,cwd=root,env=env,timeout=15)
 rows.append(dict(name='空设备stdin EOF正控制',exit=r.returncode,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode(),passed=r.returncode==0 and not r.stderr and json.loads(r.stdout)['result']['files']==1 and json.loads(r.stdout)['result']['lines']==0));save()
completed=True;save();print(f'{sum(x["passed"] for x in rows)}通过，{sum(not x["passed"] for x in rows)}失败');raise SystemExit(int(any(not row['passed'] for row in rows)))
