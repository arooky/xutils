"""真实AOT任务/参数/字节与错误恢复；仅合成仓库。"""
import argparse,base64,hashlib,json,os,subprocess,sys
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--fixtures',required=True,type=Path);p.add_argument('--report',required=True,type=Path);p.add_argument('--diagnose',action='store_true');a=p.parse_args()
exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);repo=root/'repo';repo.mkdir();empty=root/'empty-config';empty.write_text('')
(root/'template').mkdir()
(root/'hooks').mkdir()
env={k:v for k,v in os.environ.items() if not k.upper().startswith('GIT_')}
env.update(GIT_TEMPLATE_DIR=str(root/'template'),USERPROFILE=str(root),XDG_CONFIG_HOME=str(root))
env={**env,'GIT_CONFIG_GLOBAL':str(empty),'GIT_CONFIG_SYSTEM':str(empty),'GIT_CONFIG_NOSYSTEM':'1','HOME':str(root),'NO_COLOR':'1','LC_ALL':'C.UTF-8'}
rows=[]
def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows)),ensure_ascii=False,indent=2),encoding='utf-8')
def git(*args):
 q=subprocess.run(['git','-C',str(repo),'-c','core.hooksPath='+str(root/'hooks'),*args],env=env,capture_output=True,timeout=10);assert q.returncode==0,(args,q.stderr);return q.stdout.decode().strip()
git('init','-q','-b','master');git('config','user.name','合成作者😀');git('config','user.email','probe@example.invalid')
for name in ['README.md','gitwhy','gitwhy.exe','中文 文件😀.txt','--man','@literal']:(repo/name).write_text('第一行\n第二行\n',encoding='utf-8')
git('add','.');git('-c','commit.gpgsign=false','commit','-qm','初始中文😀');old=git('rev-parse','HEAD')
(repo/'README.md').write_text('修改第一行\n第二行\n',encoding='utf-8');git('add','README.md');git('-c','commit.gpgsign=false','commit','-qm','更新主题😀')
(repo/'args.rsp').write_text('gitwhy\n--json\n',encoding='utf-8');(repo/'cycle.rsp').write_text('@cycle.rsp\n');(repo/'history.rsp').write_text('--history\nREADME.md\n--json\n');(repo/'bom.rsp').write_text('# 注释\n"gitwhy"\n--json',encoding='utf-16')
def query(name,args,code,check=lambda q:True):
 q=subprocess.run([str(exe),*args],cwd=repo,env=env,capture_output=True,timeout=12)
 try:passed=q.returncode==code and check(q)
 except (ValueError,KeyError,TypeError):passed=False
 rows.append(dict(name=name,args=args,cwd=str(repo),exit=q.returncode,expected=code,stdout_base64=base64.b64encode(q.stdout).decode(),stderr_base64=base64.b64encode(q.stderr).decode(),passed=bool(passed)));save();return q

def model(q):
 x=json.loads(q.stdout);return x['ok'] and x['tool']=='gitwhy' and x['version']=='0.9.1' and not q.stderr
query('版本',['-V'],0,lambda q:q.stdout.decode().strip()=='gitwhy 0.9.1' and not q.stderr)
query('根帮助',['-h'],0,lambda q:'示例:' in q.stdout.decode() and '--completion' in q.stdout.decode() and '退出码:' not in q.stdout.decode() and not q.stderr)
for name,args in [('最后变更',['README.md']),('JSON',['--json','README.md']),('follow',['--follow','README.md']),('line',['--line','1','README.md']),('history',['--history','2','README.md']),('lines',['--lines','1:2','README.md']),('revision',['--revision','HEAD','--line','1','README.md'])]:
 query('帮助例-'+name,args,0,lambda q:bool(q.stdout) and not q.stderr)
query('帮助例-文件同次修改',['README.md','--show-files'],0,lambda q:q.stdout.endswith(b'files      1\n  README.md\n') and not q.stderr)
query('帮助例-行所属提交',['--line','1','README.md','--show-files'],0,lambda q:q.stdout.endswith(b'files      1\n  README.md\n') and not q.stderr)
expected=['--man','@literal','README.md','gitwhy','gitwhy.exe','中文 文件😀.txt']
query('快照第二行归属根提交',['--revision','HEAD','--line','2','README.md','--show-files','--json'],0,
      lambda q:model(q) and json.loads(q.stdout)['result']['sha']==old and json.loads(q.stdout)['result']['files']==expected)
query('旧轨不出现清单',['--json','README.md'],0,lambda q:model(q) and 'files' not in json.loads(q.stdout)['result'])
for options in (['--lines','1:2'],['--history','1']):
 query('清单与多条归属冲突',['--json','--show-files',*options,'README.md'],2,
       lambda q:not q.stderr and json.loads(q.stdout)['error']['code']=='usage' and json.loads(q.stdout)['result'] is None)
for name in ['gitwhy','gitwhy.exe','中文 文件😀.txt']:
 query('同名或Unicode-'+name,['--json',name],0,model)
 query('首位置-'+name,[name,'--json'],0,model)
query('默认history路径不吞',['--history','README.md','--json'],0,lambda q:model(q) and json.loads(q.stdout)['result']['history']==10)
query('历史快照',['--revision',old,'--json','README.md'],0,lambda q:model(q) and json.loads(q.stdout)['result']['sha']==old)
query('可选历史带路径',['--history=2','--json','README.md'],0,lambda q:model(q) and len(json.loads(q.stdout)['result']['commits'])==2)
for name in ['--man','@literal','gitwhy']:
 query('字面分隔-'+name,['--json','--',name],0,model)
(repo/'literal.rsp').write_text('--json --history -- @literal');(repo/'value.rsp').write_text('2 gitwhy --json');(repo/'bool.rsp').write_text('--stat=gitwhy');
query('响应跨边界可选值',['--history','@value.rsp'],0,model)
query('响应布尔附加值',['@bool.rsp'],2)
for name in ['args.rsp','history.rsp','bom.rsp','literal.rsp']:query('响应-'+name,['@'+name],0,model)
for name,args,code in [('循环',['@cycle.rsp'],2),('缺失响应',['@missing.rsp'],2),('目录响应',['@.'],2),('缺路径',[],2),('多路径',['gitwhy','README.md'],2),('未知选项',['--bogus','--','gitwhy'],2),('行号',['--line','0','gitwhy'],3),('区间',['--lines','2:1','gitwhy'],3),('互斥',['--line','1','--lines','1:2','gitwhy'],2),('工件混路径',['--man','gitwhy'],2),('补全混业务',['--completion','bash','--json'],2),('man false',['--man=false'],2),('非法shell',['--completion','fish'],2),('无历史',['--json','missing.txt'],4),('附加bool不是路径',['--stat=gitwhy'],2)]:
 query('负例-'+name,args,code)
for shell in ['bash','zsh','pwsh']:query('工件-'+shell,['--completion',shell],0,lambda q:bool(q.stdout) and not q.stderr)
query('手册',['--man'],0,lambda q:'.TH GITWHY' in q.stdout.decode() and '0.9.1' in q.stdout.decode() and not q.stderr)
q=query('非BMP人类',['中文 文件😀.txt'],0,lambda q:'合成作者😀' in q.stdout.decode('utf-8') and '初始中文😀' in q.stdout.decode('utf-8'))
with (root/'human-output.bin').open('wb') as out:r=subprocess.run([str(exe),'中文 文件😀.txt'],cwd=repo,env=env,stdout=out,stderr=subprocess.PIPE,timeout=10)
rows.append(dict(name='文件与管道精确字节',passed=r.returncode==0 and not r.stderr and (root/'human-output.bin').read_bytes()==q.stdout));save()
if os.name!='nt':
 special='前\\缀\r\n\t"尾 '
 (repo/special).write_text('测试',encoding='utf-8')
 (repo/'README.md').write_text('另一次修改\n',encoding='utf-8')
 git('add','--','README.md',special);git('-c','commit.gpgsign=false','commit','-qm','特殊名称')
 query('特殊路径精确字节',['README.md','--show-files','--json'],0,
       lambda q:model(q) and json.loads(q.stdout)['result']['files']==['README.md',special])
 broken=os.fsencode(repo)+b'/bad-\xff'
 with open(broken,'wb') as f:f.write(b'bad')
 (repo/'README.md').write_text('另一行\n',encoding='utf-8')
 git('add','--','README.md',broken);git('-c','commit.gpgsign=false','commit','-qm','无效编码')
 query('同提交非法UTF8不得冒充完整清单',['README.md','--show-files','--json'],1,
       lambda q:not q.stderr and json.loads(q.stdout)['error']['code']=='git_failed' and json.loads(q.stdout)['result'] is None)
 os.mkfifo(repo/'pipe.rsp');query('FIFO响应不阻塞',['@pipe.rsp'],2)
# 两个输出通道真实断管：关闭读端，只验证有界失败及无栈。
for channel,args in [('stdout',['--man']),('stderr',['--invalid-option'])]:
 rd,wr=os.pipe();os.close(rd)
 try:
  kw={channel:wr,('stderr' if channel=='stdout' else 'stdout'):subprocess.PIPE}
  q=subprocess.run([str(exe),*args],cwd=repo,env=env,timeout=10,**kw)
 finally:os.close(wr)
 rows.append(dict(name=channel+'断管',exit=q.returncode,passed=q.returncode==1));save()
# 两次提交故意分开。路径误当 glob 或 Unix 反斜杠被换成 / 时，Git 会返回较新的干扰提交。
pairs=[('file[1].txt','file1.txt')]
if os.name!='nt':
 pairs.extend([(r'x\y','x/y'),(':(glob)star*.txt','star1.txt')])
for i in (0,1):
 names=[pair[i] for pair in pairs]
 for name in names:
  (repo/name).parent.mkdir(exist_ok=True)
  (repo/name).write_text('同名对照\n',encoding='utf-8')
 git('--literal-pathspecs','add','--',*names)
 git('-c','commit.gpgsign=false','commit','-qm','目标' if i==0 else '干扰')
for name,_ in pairs:
 oid=git('--literal-pathspecs','log','-1','--format=%H','--',name)
 assert oid==git('rev-parse','HEAD~1')
 for opts in ([],['--history','2'],['--follow'],['--line','1'],['--revision','HEAD']):
  query('字面路径-'+name+'-'+','.join(opts),['--json',*opts,'--',name],0,
        lambda q:model(q) and json.loads(q.stdout)['result']['path']==name and json.loads(q.stdout)['result']['sha']==oid)
 query('字面路径文本-'+name,['--',name],0,lambda q:'目标' in q.stdout.decode() and '干扰' not in q.stdout.decode() and not q.stderr)
git('--literal-pathspecs','rm','--','file[1].txt')
git('-c','commit.gpgsign=false','commit','-qm','删除目标')
deleted=git('rev-parse','HEAD')
query('已删除字面路径',['--json','file[1].txt'],0,lambda q:model(q) and json.loads(q.stdout)['result']['sha']==deleted)
query('未提交的字面路径',['--json','file[1-2].txt'],4,
      lambda q:not q.stderr and json.loads(q.stdout)['error']['code']=='no_history' and json.loads(q.stdout)['result'] is None)
query('错误后恢复',['--json','README.md'],0,model)
before=(repo/'README.md').read_bytes()
(repo/'README.md').write_bytes(b'private-edited-line\n'+before)
query('单行默认工作树未提交',['--line','1','README.md'],4,
      lambda q:not q.stdout and '尚未提交' in q.stderr.decode() and '--revision HEAD' in q.stderr.decode() and b'private-edited-line' not in q.stderr)
query('工作树行号变化',['--line','2','README.md'],0,
      lambda q:'revision   工作树' in q.stdout.decode() and not q.stderr)
query('区间默认使用HEAD',['--lines','1:1','README.md'],0,
      lambda q:git('rev-parse','HEAD') in q.stdout.decode() and b'private-edited-line' not in q.stdout and not q.stderr)
query('工作树未提交JSON',['--json','--line','1','README.md'],4,
      lambda q:not q.stderr and json.loads(q.stdout)['error']['code']=='no_history' and '尚未提交' in json.loads(q.stdout)['error']['message'])

# 对照 Git 返回的原字段和终端文字，不能让输入改色或把字面反斜杠误认成转义。
author='作者\u202e甲'
subject='中文\x1b[31m红\x1b[0m\t\\n'
display=r'中文\x1b[31m红\x1b[0m\t\\n'
filename='名\u202e字' if os.name=='nt' else '名\u202e字\n\t\x1b\\n'
path_display=r'名\u202e字' if os.name=='nt' else r'名\u202e字\n\t\x1b\\n'
(repo/filename).write_bytes(subject.encode())
git('add','--',filename)
git('-c','user.name='+author,'-c','user.email=probe@example.invalid','-c','commit.gpgsign=false','commit','-qm',subject)
assert git('log','-1','--format=%an%x00%s')==author+'\0'+subject
for opts in ([],['-v'],['--line','1'],['--history','1','-v'],['--lines','1:1','-v']):
 query('摘要转义'+''.join(opts),[*opts,'--',filename],0,
       lambda q:not q.stderr and display.encode() in q.stdout and r'作者\u202e甲'.encode() in q.stdout
       and ('--history' in opts or path_display.encode() in q.stdout) and not any(c.encode() in q.stdout for c in '\x1b\t\u202e'))
query('原字段JSON',['--json','--',filename],0,lambda q:model(q) and json.loads(q.stdout)['result']['subject']==subject
      and json.loads(q.stdout)['result']['author_name']==author and json.loads(q.stdout)['result']['path']==filename)
query('错误原字段',['--json','--line',subject,'README.md'],3,lambda q:not q.stderr and subject in json.loads(q.stdout)['error']['message'])
query('错误转义',['--line',subject,'README.md'],3,lambda q:not q.stdout and display.encode() in q.stderr and b'\x1b' not in q.stderr)
print(f"{sum(x['passed'] for x in rows)}通过/{sum(not x['passed'] for x in rows)}失败")
raise SystemExit(0 if a.diagnose or all(x['passed'] for x in rows) else 1)
