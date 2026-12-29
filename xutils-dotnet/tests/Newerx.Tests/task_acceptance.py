"""Newerx真实产物两任务、所有帮助例、绑定/容差/恢复与精确UTF8字节；只用自建夹具。"""
import argparse,base64,hashlib,json,os,subprocess,sys
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--report',required=True,type=Path);p.add_argument('--fixtures',required=True,type=Path);a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[];completed=False;env={**os.environ,'NO_COLOR':'1'}
def save():a.report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=completed,records=rows,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows)),ensure_ascii=False,indent=2),encoding='utf-8')
def run(name,args,code,check=lambda out,err:True,data=None):
 r=subprocess.run([str(exe),*args],input=data,capture_output=True,cwd=root,env=env,timeout=8);good=False;failure=None
 try:
  out=r.stdout.decode('utf-8','strict');err=r.stderr.decode('utf-8','strict');good=r.returncode==code and not r.stdout.startswith(b'\xef\xbb\xbf') and not r.stderr.startswith(b'\xef\xbb\xbf') and check(out,err)
 except Exception as error:failure=repr(error)
 rows.append(dict(name=name,args=args,exit=r.returncode,expected_exit=code,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode(),passed=bool(good),failure=failure));save();return r

def stamp(p,t):os.utime(p,(t,t))
old=1577836800
for name in ['source.txt','build.txt','中文源😀.txt','中文产物😀.txt','wat','right.txt','man','completion','-','--man','newerx','newerx.exe']:(root/name).write_bytes(b'\xff\0contents-not-read')
for name in ['source.txt','中文源😀.txt']:stamp(root/name,old+30)
for name in ['build.txt','中文产物😀.txt']:stamp(root/name,old)
for name in ['wat','right.txt','man','completion','-','--man','newerx','newerx.exe']:stamp(root/name,old)
first='中文源😀.txt';second='中文产物😀.txt'
run('任务1源比产物新',[first,second],0,lambda o,e:'first' in o and first in o and second in o and not e)
run('任务1第二更新',[second,first],1,lambda o,e:'second' in o and not e)
run('安静输出',[first,second,'-q'],0,lambda o,e:o.replace('\r\n','\n')=='first\n' and not e)
run('详细输出',['-v',first,second],0,lambda o,e:'first_ticks' in o and not e)
def equal_comparison(out,err):
 report=json.loads(out)
 return not err and report['ok'] is False and report['result']['newer']=='equal' and report['error']['code']=='equal'
run('两项时间相同',['--json','wat','right.txt'],1,equal_comparison)
run('容差内',['--json','--tolerance','31s',first,second],1,equal_comparison)
run('恰在容差边界',['--json','--tolerance','30s',first,second],1,equal_comparison)
run('容差外',['--json','--tolerance','29s',first,second],0,lambda o,e:json.loads(o)['result']['newer']=='first' and not e)
run('负容差',['--json','--tolerance','-1s',first,second],3,lambda o,e:json.loads(o)['error']['code']=='invalid_duration' and not e)
run('负附加容差',['--json','--tolerance=-1s',first,second],3,lambda o,e:json.loads(o)['error']['code']=='invalid_duration')
for label,value in [('无单位','5'),('溢出','999999999999999999999999999s')]:run(label,['--json','--tolerance',value,first,second],3,lambda o,e:json.loads(o)['error']['code']=='invalid_duration')
for name in ['left/sub','right']:(root/name).mkdir(parents=True)
(root/'left/sub/fresh').touch();stamp(root/'left/sub/fresh',old+60);stamp(root/'left/sub',old);stamp(root/'left',old);stamp(root/'right',old+10)
run('任务2默认仅根',['--json','left','right'],1,lambda o,e:json.loads(o)['result']['newer']=='second' and 'first_evidence_path' not in json.loads(o)['result'])
run('任务2递归后代',['--json','--recursive','left','right'],0,lambda o,e:json.loads(o)['result']['newer']=='first' and json.loads(o)['result']['first_evidence_path']==str(root/'left/sub/fresh'))
folder=root/'names'/'nested';folder.mkdir(parents=True)
valid=folder/'x\ufffd.txt';valid.touch();stamp(valid,old+4)
stamp(folder,old);stamp(folder.parent,old)
args=['--json','--recursive','names','right']
run('合法U+FFFD可作为时间证据',args,1,lambda o,e:not e and json.loads(o)['result']['first_evidence_path']==str(valid))
if sys.platform=='linux':
 raw=folder/os.fsdecode(b'x\xff.txt')
 raw.touch()
 try:
  # 合法名早于产物，原始 FF 名晚于产物。误开同名项会把检查失败伪装成无需重建。
  stamp(raw,old+12);stamp(folder,old)
  def invalid_name(out,err):
   report=json.loads(out)
   return (not err and report['ok'] is False and report['result'] is None and
           report['error']['code']=='invalid_path' and str(folder) in report['error']['message'] and
           'UTF-8' in report['error']['message'] and '\ufffd' not in report['error']['message'])
  run('非UTF8与合法名碰撞时不给结论',args,3,invalid_name)
  run('非UTF8在第二棵树也停止比较',['--json','--recursive','right','names'],3,invalid_name)
  run('非UTF8文本诊断无赢家',['--recursive','names','right'],3,lambda o,e:not o and str(folder) in e and 'UTF-8' in e)
  run('默认只比较根不受后代影响',['--json','names','right'],1,lambda o,e:not e and json.loads(o)['result']['newer']=='second')
  valid.unlink()
  run('仅有非UTF8名称也准确归因',args,3,invalid_name)
 finally:
  raw.unlink()
run('递归文件不允许',['--json','--recursive',first,second],3,lambda o,e:json.loads(o)['result'] is None and json.loads(o)['error']['code']=='invalid_path')
run('缺失错误无赢家',['--json',first,'不存在中文'],4,lambda o,e:json.loads(o)['result'] is None and json.loads(o)['error']['code']=='not_found')
run('输入缺失也不触发构建',['--json','不存在中文',second],4,lambda o,e:json.loads(o)['result'] is None and json.loads(o)['error']['code']=='not_found')
run('空路径',['--json','',second],3,lambda o,e:json.loads(o)['error']['code']=='invalid_path')
for args in [[],[first],[first,second,first],['--completion'],['--man','--json'],['--completion','bash',first,second]]:run('用法拒绝-'+repr(args),args,2)
for option in ['--json=wat','--verbose=wat','-qwat','-vwat','-vq=wat','-vv=wat']:run('不泄漏位置-'+option,[option,'right.txt'],2,lambda o,e:'first_mtime' not in o)
for option in ['-qfalse','-vqfalse','-vq=false','-vv']:run('合法组合-'+option,[option,'wat','wat'],1)
run('平坦名称',['man','completion'],1)
for args in [['newerx','wat'],['./newerx','wat'],[str(root/'newerx'),'wat'],['newerx.exe','wat'],['wat','newerx']]:run('工具同名路径-'+repr(args),args,1)
(root/'tool-name.rsp').write_text('newerx wat\n',encoding='utf-8');run('响应内工具同名路径',['@tool-name.rsp'],1)
run('字面减号',['-','-'],1,data=b'\xff\0')
run('物理消歧',['--json','--','--man','--man'],1,lambda o,e:json.loads(o)['result']['first']=='--man')
(root/'args.rsp').write_text('--json --tolerance 30s "'+first+'" "'+second+'"\n',encoding='utf-8')
run('响应文件',['@args.rsp'],1,lambda o,e:json.loads(o)['result']['newer']=='equal')
(root/'args.rsp').write_text('--json=wat right.txt\n',encoding='utf-8');run('响应边界',['@args.rsp'],2)
(root/'cycle.rsp').write_text('@cycle.rsp\n',encoding='utf-8');run('响应循环拒绝',['@cycle.rsp'],2,lambda o,e:'循环引用' in e)
(root/'nested.rsp').write_text('@args.rsp\n',encoding='utf-8');run('嵌套非法附加值',['@nested.rsp'],2)
(root/'args.rsp').write_text('--json "wat" "wat"\n',encoding='utf-16');run('响应UTF16旧能力',['@args.rsp'],1,lambda o,e:json.loads(o)['result']['newer']=='equal')
# 五条原帮助例逐条实际执行，夹具时间固定；生成工件两例也实际落文件。
for name in ['samples/fixtures/tree/src/main.cpp','samples/fixtures/tree/docs/README.md']:
 f=root/name;f.parent.mkdir(parents=True,exist_ok=True);f.touch();stamp(f,old)
for name in ['samples/fixtures/tree/src','samples/fixtures/tree/docs']:stamp(root/name,old)
src='samples/fixtures/tree/src/main.cpp';doc='samples/fixtures/tree/docs/README.md'
examples=[[src,src],['--json',src,doc],['--tolerance','1s',src,src],['samples/fixtures/tree/src','samples/fixtures/tree/docs'],['--recursive','samples/fixtures/tree/src','samples/fixtures/tree/docs']]
for i,args in enumerate(examples):run('帮助例'+str(i+1),args,1)
for label,args in [('补全例',['--completion','bash']),('手册例',['--man'])]:
 r=run(label,args,0,lambda o,e:bool(o) and not e);(root/('newerx.1' if label=='手册例' else 'newerx-completion.bash')).write_bytes(r.stdout)
for args,code in [(['source.txt','build.txt'],0),(['--tolerance','1s','source.txt','build.txt'],0)]:run('手册示例-'+repr(args),args,code)
for name in ['src','build']:(root/name).mkdir();stamp(root/name,old)
run('手册递归示例',['--recursive','src','build'],1)
run('帮助文件JSON示例',['--json','source.txt','build.txt'],0,lambda o,e:json.loads(o)['result']['newer']=='first' and not e)
run('帮助目录示例',['src','build'],1,lambda o,e:'equal' in o and not e)
run('手册JSON示例',['--json','src','build'],1)
run('帮助语言',['-h'],0,lambda o,e:'比较两个路径' in o and '查看版本' in o and 'envelope' not in o and '退出码:' not in o and not e)
run('帮助明确检查失败',['--help'],0,lambda o,e:all(t in o for t in ('检查失败','首次构建','路径缺失返回 4','无权读取返回 5','含边界')) and not e)
# stdout管道和二进制重定向文件逐字比较，路径含非BMP，不能用屏幕API替代。
r=run('中文非BMP精确管道',[first,second],0,lambda o,e:first in o and second in o and not e)
with (root/'结果.bin').open('wb') as out,(root/'诊断.bin').open('wb') as err:child=subprocess.run([str(exe),first,second],stdout=out,stderr=err,cwd=root,env=env,timeout=8)
rows.append(dict(name='中文非BMP精确文件',passed=child.returncode==0 and (root/'结果.bin').read_bytes()==r.stdout and not (root/'诊断.bin').read_bytes()));save()
run('错误后恢复',[first,second],0,lambda o,e:first in o and not e)
completed=True;save();print(json.dumps(dict(passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows))));raise SystemExit(int(any(not r['passed'] for r in rows)))
