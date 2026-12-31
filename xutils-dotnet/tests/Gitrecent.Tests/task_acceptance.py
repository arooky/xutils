"""实际发布产物的两项日常任务、帮助例子、恢复与标准流边界；只使用私有合成仓库。"""
import argparse, base64, datetime, hashlib, json, os, subprocess, sys
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('executable',type=Path);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--report',type=Path,required=True)
a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False)
empty=root/'empty-config';empty.write_text('',encoding='utf-8');(root/'empty-template').mkdir();(root/'empty-hooks').mkdir()
env={k:os.environ[k] for k in ['PATH','SystemRoot','WINDIR','TEMP','TMP'] if k in os.environ}
env.update(HOME=str(root),USERPROFILE=str(root),XDG_CONFIG_HOME=str(root),NO_COLOR='1',GIT_CONFIG_GLOBAL=str(empty),GIT_CONFIG_SYSTEM=str(empty),GIT_CONFIG_NOSYSTEM='1',GIT_TEMPLATE_DIR=str(root/'empty-template'))
rows=[];completed=False;unexpected=None

def save():
 a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=completed,unexpected_failure=unexpected,records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows)),ensure_ascii=False,indent=2),encoding='utf-8')
def fail(kind,error,trace):
 global unexpected
 unexpected=dict(type=kind.__name__,reason=str(error));save();sys.__excepthook__(kind,error,trace)
sys.excepthook=fail
repo=root/'中文 空格仓库';repo.mkdir()
def git(*args, extra=None):
 r=subprocess.run(['git','-C',str(repo),'-c','core.hooksPath='+str(root/'empty-hooks'),'-c','commit.gpgsign=false',*args],capture_output=True,env={**env,**(extra or {})},timeout=15)
 assert r.returncode==0,(args,r.stdout,r.stderr)
 return r.stdout.decode('utf-8','strict').strip()
git('init','-q','-b','master');git('config','user.name','合成作者');git('config','user.email','probe@example.invalid')
for i,(name,subject) in enumerate([('README.md','说明初始化'),('src/中文 文件.cs','新增中文功能😀'),('docs/说明.md','补充文档')]):
 target=repo/name;target.parent.mkdir(parents=True,exist_ok=True);target.write_text('合成内容\n',encoding='utf-8')
 git('add','--',name)
 date=(datetime.datetime.now(datetime.timezone(datetime.timedelta(hours=8)))-datetime.timedelta(days=2-i)).replace(microsecond=0).isoformat()
 git('commit','-q','-m',subject,extra={'GIT_AUTHOR_DATE':date,'GIT_COMMITTER_DATE':date})
 if i==0:git('tag','base')
git('tag','topic')

def run(name,args,expected=0,check=None,data=None,cwd=repo,channel='stdout'):
 r=subprocess.run([str(exe),*args],input=data,capture_output=True,cwd=cwd,env=env,timeout=15)
 row=dict(name=name,args=args,exit=r.returncode,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode(),passed=False)
 rows.append(row)
 try:
  text=r.stdout.decode('utf-8','strict');error=r.stderr.decode('utf-8','strict')
  value=json.loads(text) if '--json' in args else text
  row['passed']=r.returncode==expected and not (r.stderr if channel=='stdout' else r.stdout) and not r.stdout.startswith(b'\xef\xbb\xbf') and not r.stderr.startswith(b'\xef\xbb\xbf') and (check(value,error) if check else True)
 except (ValueError,UnicodeError,KeyError,TypeError) as e:row['reason']=str(e)
 save();return r

def count(n):return lambda v,e:v['ok'] and v['version']=='0.13.1' and v['result']['commit_count']==n
help=run('完整帮助',['--help'],check=lambda v,e:v.startswith('查看近期提交、作者和文件变更，并按条件筛选。') and '退出码:' in v and 'envelope' not in v and '查看版本' in v)
run('根短帮助',['-h'],check=lambda v,e:len(v.splitlines())<=24 and '  gitrecent' in v.splitlines() and '  gitrecent --limit 5 -- README.md' in v.splitlines() and 'gitrecent --help' in v and '磁盘内容' in v)
run('短帮助按文件筛选',['--limit','5','--','README.md'],check=lambda v,e:'commits    1' in v and '说明初始化' in v)
run('例1当前仓库',[],check=lambda v,e:'commits    3' in v and '新增中文功能😀' in v)
run('例2近7天JSON',['--days','7','--json'],check=count(3))
run('例3原始时间串',['--since','2 weeks ago','--json'],check=count(3))
run('例4第一父提交',['--first-parent'],check=lambda v,e:'commits    3' in v)
run('例5路径筛选',['--','README.md'],check=lambda v,e:'commits    1' in v and '说明初始化' in v)
run('例6目录统计',['--group','directory','--limit','5'],check=lambda v,e:'directories' in v and 'docs' in v and 'src' in v)
run('例7扩展名筛选',['--extensions','cs,md'],check=lambda v,e:'commits    3' in v)
run('例8每日计数',['--heatmap','--json'],check=lambda v,e:sum(x['commits'] for x in v['result']['heatmap'])==3)
run('例9两点范围',['--range','base..topic','--json'],check=lambda v,e:v['result']['commit_count']==2 and v['result']['limit'] is None and not v['result']['range']['truncated'])
run('例10补全文件',['--completion','bash'],check=lambda v,e:'complete -o filenames -F _gitrecent_complete gitrecent' in v)
run('例11完整手册',['--man'],check=lambda v,e:'.TH GITRECENT 1' in v and '64MiB' in v and '退出码:' in v)
files=['README.md','docs/说明.md','src/中文 文件.cs']
# 夹具用 write_text 的默认换行，索引和输出都须保留宿主行尾。
run('例21索引文件原始内容',['--staged-content','README.md'],check=lambda v,e:v=='合成内容'+os.linesep)
run('例12触及文件清单',['--files-only'],check=lambda v,e:v=='\n'.join(files)+'\n')
run('例13逐条NUL终止',['--files-only','-0'],check=lambda v,e:v=='\0'.join(files)+'\0')
run('例14仅现有普通文件',['--files-only','--existing','-0'],check=lambda v,e:v=='\0'.join(files)+'\0')
run('例15净变化清单',['--files-only','--net','--range','base..topic'],check=lambda v,e:v=='\n'.join(files[1:])+'\n')
run('例16净变化状态明细',['--net','--range','base..topic','--renames','--status','AMR','--json'],
    check=lambda v,e:v['ok'] and v['result']['change_count']==2 and v['result']['changes']==[dict(status='A',path=f,old_path=None,similarity=None) for f in files[1:]])
run('例17改名清单为空',['--net','--range','base..topic','--renames','--status','R','--files-only','-0'],check=lambda v,e:v=='')
run('清单相对调用目录',['--files-only','--existing','--zero',str(repo)],cwd=root,check=lambda v,e:v==''.join(repo.name+'/'+f+'\0' for f in files))
run('空范围零字节',['--files-only','-0','--range','topic..topic'],check=lambda v,e:v=='')
for shell in ['zsh','pwsh']:run('补全生成-'+shell,['--completion',shell])
run('筛选扩展名再聚合',['--json','--extensions','cs','--group','directory','--heatmap'],check=lambda v,e:v['result']['commit_count']==1 and v['result']['files'][0]['path']=='src/中文 文件.cs' and v['result']['groups'][0]['name']=='src')
run('范围截取后扩展过滤',['--json','--range','base..topic','--limit','1','--extensions','cs'],check=lambda v,e:v['result']['commit_count']==0 and v['result']['range']['truncated'])
run('中文作者和显式仓库',['--json','--author','合成作者',str(repo)],check=count(3),cwd=root)
(repo/'src/subdir').mkdir()
run('子目录查询pathspec仍相对根',['--json',str(repo/'src/subdir'),'--','README.md'],check=count(1),cwd=root)
run('无匹配成功',['--json','--author','no-such-author'],check=count(0))
run('只列文件排行',['-q'],check=lambda v,e:'\tREADME.md' in v and 'commits    ' not in v)
run('详细列出Unicode文件',['-v'],check=lambda v,e:'probe@example.invalid' in v and 'src/中文 文件.cs' in v)
run('stdin字节不作为查询输入',['--json'],data=b'\xff\x00\x1a\xef\xbb\xbf',check=count(3))
for name in ['completion','man']:
 (repo/name).mkdir();run('普通仓库目录-'+name,['--json',name],check=count(3))
for name,args,code,error in [
 ('缺值JSON',['--json','--limit'],2,'usage'),('时间冲突',['--json','--days','7','--since','yesterday'],2,'usage'),
 ('非法范围',['--json','--range','a...b'],3,'invalid_range'),('不存在端点',['--json','--range','no-such..HEAD'],3,'invalid_range'),
 ('非法数量',['--json','--limit','0'],3,'invalid_limit'),('缺失仓库',['--json',str(root/'不存在仓库')],4,'not_found'),
 ('非法扩展名',['--json','--extensions','cs,,md'],3,'invalid_extensions'),('文档查询冲突',['--json','--man'],2,'usage'),
]:run(name,args,code,check=lambda v,e,code=error:not v['ok'] and v['error']['code']==code)
run('人类错误恢复',['--limit','0'],3,channel='stderr',check=lambda v,e:'gitrecent --man' in e)
run('失败之后继续查询',['--json'],check=count(3))
# 文件重定向必须逐字保留相同的UTF8输出，包括非BMP提交主题。
normal=run('文件对照输出',['--json'])
outfile=root/'结果文件.json';errfile=root/'错误文件.txt'
with outfile.open('wb') as out,errfile.open('wb') as err:
 result=subprocess.run([str(exe),'--json'],stdout=out,stderr=err,stdin=subprocess.DEVNULL,cwd=repo,env=env,timeout=15)
rows.append(dict(name='真实文件重定向精确字节',passed=result.returncode==0 and outfile.read_bytes()==normal.stdout and errfile.read_bytes()==b''));save()
human=run('人类管道严格UTF8非BMP',[],check=lambda v,e:'新增中文功能😀' in v)
human_file=root/'人类摘要.txt'
with human_file.open('wb') as out:
 result=subprocess.run([str(exe)],stdout=out,stderr=subprocess.PIPE,stdin=subprocess.DEVNULL,cwd=repo,env=env,timeout=15)
rows.append(dict(name='人类文件重定向精确保留非BMP字节',passed=result.returncode==0 and not result.stderr and human_file.read_bytes()==human.stdout and '😀'.encode('utf-8') in human_file.read_bytes()));save()
for channel in ['stdout','stderr']:
 read,write=os.pipe();os.close(read)
 try:
  kwargs={channel:write,('stderr' if channel=='stdout' else 'stdout'):subprocess.PIPE}
  child=subprocess.Popen([str(exe),*(['--man'] if channel=='stdout' else ['--limit','0'])],stdin=subprocess.DEVNULL,cwd=repo,env=env,**kwargs)
 finally:os.close(write)
 out,err=child.communicate(timeout=15)
 visible=(err if channel=='stdout' else out) or b''
 rows.append(dict(name=channel+'断管',exit=child.returncode,visible_base64=base64.b64encode(visible).decode(),passed=child.returncode==1 and b'System.' not in visible and b'Unhandled' not in visible));save()
if os.name != 'nt':
 for name in ['尾空白 ', '换\n行', '回\r车', '双"引号', '反\\斜杠', '制\t表', '😀', '-', '管道', '链接', '目录/文件']:
  p=repo/name;p.parent.mkdir(exist_ok=True);p.write_text('数据',encoding='utf-8')
 git('add','--','.')
 git('commit','-m','特殊路径')
 (repo/'链接').unlink();(repo/'链接').symlink_to('README.md')
 (repo/'目录').rename(repo/'原目录');(repo/'目录').symlink_to('原目录',target_is_directory=True)
 (repo/'管道').unlink();os.mkfifo(repo/'管道')
 wanted=['尾空白 ', '换\n行', '回\r车', '双"引号', '反\\斜杠', '制\t表', '😀', './-']
 run('特殊路径和非普通文件过滤',['--files-only','--existing','--limit','1','-0'],check=lambda v,e:sorted(v.split('\0'))==sorted(wanted+['']))
 run('拒绝多行路径且无部分输出',['--files-only','--limit','1'],3,channel='stderr',check=lambda v,e:'-0' in e)
 if os.geteuid()!=0:
  (repo/'src').chmod(0)
  try:run('元数据不可访问无部分清单',['--files-only','--existing','-0'],5,channel='stderr',check=lambda v,e:'permission denied' in e)
  finally:(repo/'src').chmod(0o700)
# 独立的未诞生分支，核对原始 NUL 字节、Git 状态和产品调用前后的工作树。
repo=root/'提交前';repo.mkdir()
git('init','-q','-b','main')
app=repo/'中 文.txt'
app.write_bytes(b'one\n')
git('add','--',app.name)
app.write_bytes(b'two\nthree\n')
(repo/'.git/info').mkdir(exist_ok=True)
(repo/'.git/info/exclude').write_bytes(b'*.tmp\n')
(repo/'ignored.tmp').write_bytes(b'ignored')
names=['-', '新 文件.md']
if os.name!='nt': names.insert(1,'换\n行')
for name in names:(repo/name).write_bytes(b'text')
def snapshot():
 return {p.relative_to(repo): (p.read_bytes(),p.stat().st_mtime_ns) for p in repo.rglob('*') if p.is_file()}
assert git('diff','--cached','--name-status','-z')=='A\0'+app.name+'\0'
assert git('diff','--name-status','-z')=='M\0'+app.name+'\0'
assert git('ls-files','--others','--exclude-standard','-z')=='\0'.join(names)+'\0'
assert git('status','--porcelain=v2','-z').startswith('1 AM ')
before=snapshot()
run('例18已暂存',['--staged'],cwd=repo,check=lambda v,e:v=='已暂存 1 项\nA\t"中 文.txt"\n')
run('例19未暂存',['--unstaged','--json'],cwd=repo,check=lambda v,e:v['result']['source']=='unstaged' and
    v['result']['changes']==[dict(status='M',path=app.name,old_path=None,similarity=None)])
run('例20未跟踪清单',['--untracked','--files-only','--existing','-0'],cwd=repo,
    check=lambda v,e:v.encode()==('\0'.join(['./-',*names[1:]])+'\0').encode())
run('未跟踪来源和状态',['--untracked','--json'],cwd=repo,check=lambda v,e:v['result']['source']=='untracked' and
    [(c['status'],c['path']) for c in v['result']['changes']]==[('?',name) for name in names])
run('暂存清单读当前内容',['--staged','--renames','--status','AMR','--files-only','--existing','-0'],cwd=repo,
    check=lambda v,e:v==app.name+'\0' and (repo/v[:-1]).read_bytes()==b'two\nthree\n')
if os.name!='nt':
 run('未跟踪清单换行拒绝',['--untracked','--files-only'],3,cwd=repo,channel='stderr',check=lambda v,e:'-0' in e)
assert snapshot()==before and git('show',':'+app.name)=='one'

# 对照 Git 返回的原字段和终端文字，不能让输入改色或把字面反斜杠误认成转义。
author='作者\u202e甲'
subject='中文\x1b[31m红\x1b[0m\t\\n'
display=r'中文\x1b[31m红\x1b[0m\t\\n'
filename='名\u202e字' if os.name=='nt' else '名\u202e字\n\t\x1b\\n'
path_display=r'名\u202e字' if os.name=='nt' else r'名\u202e字\n\t\x1b\\n'
git('-c','user.name=合成作者','-c','user.email=probe@example.invalid','commit','-qm','基线')
(repo/filename).write_bytes(subject.encode())
git('add','--',filename)
git('-c','user.name='+author,'-c','user.email=probe@example.invalid','-c','commit.gpgsign=false','commit','-qm',subject)
assert git('log','-1','--format=%an%x00%s')==author+'\0'+subject
for opts in ([],['-v']):
 run('摘要转义'+''.join(opts),[*opts,'--limit','1'],cwd=repo,
     check=lambda v,e:display in v and path_display in v and r'作者\u202e甲' in v and not any(c in v for c in '\x1b\t\u202e'))
run('原字段JSON',['--json','--limit','1'],cwd=repo,check=lambda v,e:
    v['result']['commits'][0]['subject']==subject and v['result']['commits'][0]['author_name']==author and v['result']['commits'][0]['files']==[filename])
run('排行管道保留路径',['-q','--limit','1'],cwd=repo,check=lambda v,e:v=='1\t'+filename+'\n')
run('NUL清单保留路径',['--files-only','-0','--limit','1'],cwd=repo,check=lambda v,e:v==filename+'\0')
run('暂存原始正文',['--staged-content',filename],cwd=repo,check=lambda v,e:v==subject)
run('错误原字段',['--json','--group',subject],3,cwd=repo,check=lambda v,e:subject in v['error']['message'])
run('错误转义',['--group',subject],3,cwd=repo,channel='stderr',check=lambda v,e:display in e and '\x1b' not in e)
completed=True;save();print(f'{sum(x["passed"] for x in rows)}通过，{sum(not x["passed"] for x in rows)}失败')
raise SystemExit(int(any(not x['passed'] for x in rows)))
