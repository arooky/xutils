"""核对20261123第一阶段的完整性与诊断证据；不是产品全功能验收。
诊断检查要求既定故障被复现。修复产品之后不可沿用此判定作为修复门禁。
"""
import argparse
import ast
import hashlib
import json
from pathlib import Path
import re
import subprocess

ROOT=Path(__file__).resolve().parents[2]
REPORT=ROOT/'docs/workflow/reviews/20261123-phase1.md'
DATA=ROOT/'docs/workflow/reviews/20261123-phase1-evidence.json'

def read_json(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))
def require(condition,message):
    if not condition:raise RuntimeError(message)
def git(*args):return subprocess.check_output(['git',*args],cwd=ROOT,text=True,encoding='utf-8').strip()

def inventory(data,inspection):
    rows=data['inventory'];actual=inspection['tools']
    require(len(rows)==30 and len({r['tool'] for r in rows})==30,'清单不是30个独立工具')
    require({r['tool'] for r in rows}=={r['tool'] for r in actual},'清单与仓库工具集合不符')
    require(not inspection['remotes'],'当前远端状态已改变，不能复用无remote结论')
    drift=[]
    for row in rows:
        name=row['tool'];now=next(r for r in actual if r['tool']==name)
        require(now['effectiveVersion']==row['version']==now['designVersion'],name+'源码/设计版本不一致')
        require(now['tag']==row['tag'] and now['tagType']=='tag' and now['mergedIntoMaster'],name+'标签关系不符')
        for key in ['source','design','test_example']:require((ROOT/row[key]).is_file(),name+'证据路径缺失:'+key)
        require(row['version'] in (ROOT/row['source']).read_text(encoding='utf-8'),name+'工作树源码版本改变')
        binary=Path(row['path']).expanduser()
        require(hashlib.sha256(binary.read_bytes()).hexdigest()==row['installed_sha256'],name+'安装产物变化')
        version=subprocess.run([binary,'--version'],capture_output=True,timeout=15)
        help_result=subprocess.run([binary,'--help'],capture_output=True,timeout=15)
        require(version.returncode==0 and help_result.returncode==0,name+'版本/帮助启动失败')
        require(version.stdout.decode('utf-8').strip()==row['installed_version'],name+'版本输出变化')
        require(help_result.stdout.decode('utf-8').strip(),name+'帮助为空')
        if not row['version_matches']:drift.append(name)
    require(drift==['encx'],'安装漂移清单不符')
    require([r['tool'] for r in actual if r['issues']]==['encx'],'新的源码/标签问题需要归档')
    return {'tools':30,'help_version_commands':60,'installed_version_drift':drift,'scope':'仅版本/帮助与静态事实'}

def documents(data):
    text=REPORT.read_text(encoding='utf-8')
    matrix=re.findall(r'^\| ([a-z]+) (\d+\.\d+\.\d+) \|',text,re.M)
    require(dict(matrix)=={r['tool']:r['version'] for r in data['inventory']},'任务矩阵工具或版本不一致')
    require(len(matrix)==30,'任务矩阵有缺失/重复')
    ids=re.findall(r'^\| (F\d{2}) / P[123] \|',text,re.M)
    require(ids==[f'F{i:02}' for i in range(1,16)],'有限问题表不完整')
    checked=0
    for path in [REPORT,ROOT/'docs/workflow/batches/20261123-phase1.md',ROOT/'README.md']:
        for link in re.findall(r'\[[^\]]+\]\(([^)]+)\)',path.read_text(encoding='utf-8')):
            if link.startswith(('http://','https://','#')):continue
            require((path.parent/link.split('#')[0]).exists(),str(path.relative_to(ROOT))+':失效链接 '+link)
            checked+=1
    readme=(ROOT/'README.md').read_text(encoding='utf-8')
    for r in data['inventory']:
        line=next(line for line in readme.splitlines() if line.startswith('| '+r['tool']+' |'))
        require('v'+r['version']+' 本地已集成' in line,r['tool']+'README状态未统一')
    require('shared/XUtils.Cli' not in readme and 'internal/cliout' not in readme,'README仍有虚构目录')
    require('实现与验收中' not in readme and '本地开发' not in readme,'README仍有已核实陈旧状态')
    require('产品故障尚未修复' in (ROOT/'docs/workflow/baseline.md').read_text(encoding='utf-8'),'基线未披露当前缺陷')
    for p in [ROOT/'scripts/tests/console-render-probe.py',ROOT/'scripts/tests/phase1-risk-probe.py',Path(__file__).resolve()]:ast.parse(p.read_text(encoding='utf-8'))
    return {'tools_with_tasks':30,'finite_issues':len(ids),'local_links':checked,'python_syntax':'通过'}

def reproduction(data,directory):
    console=read_json(directory/'console-final/summary.json')
    risk=read_json(directory/'risk-final/summary.json')
    require(console['controls_ok'] and console['exit_codes_ok'],'控制台控制或退出码不符合预期')
    require(len(console['records'])==30 and len(console['artifacts'])==2,'控制台矩阵不完整')
    for row in console['records']:
        expect_good=row['mode']=='pipe' or row.get('cp_before')==65001
        require(row['has_expected']==expect_good,'显示结果不符合既定复现，需要重评')
        if row['mode']!='pipe':require(row['cp_before']==row['cp_after'],'控制台代码页副作用')
    for i,row in enumerate(console['artifacts']):require(row['sha256']==data['console']['artifacts'][i]['sha256'],'控制台产物哈希漂移')
    require(risk['controls_ok'] and risk['encx_collision_reproduced'] and risk['scale_runs_ok'],'风险复现控制失败')
    require(len(risk['encx'])==2 and len(risk['diffline'])==4 and len(risk['logx'])==3,'风险矩阵不完整')
    for name,row in risk['artifacts'].items():require(row['sha256']==data['risk']['artifacts'][name]['sha256'],'风险产物哈希漂移')
    require(not risk['encx'][1]['unrelated_exists'],'碰撞样本未复现丢失')
    for row in risk['logx']:require(json.loads(row['stdout'])['result']['matched']==0,'日志样本误命中')
    # 仅检查测量有效，不以机器相关的时延/内存数字写死跨机器性能门禁。
    require(all(r['peak_working_set']>0 for k in ['encx','diffline','logx'] for r in risk[k]),'内存测量无效')
    return {'console_cases':30,'display_defects':12,'encx_collision':'已复现','bounded_resource_samples':7,'meaning':'诊断通过，产品缺陷未修复'}

def review(data):
    require(not git('status','--porcelain'),'最终验收工作树不干净')
    subprocess.run(['git','diff','--check',data['source_base'],'HEAD'],cwd=ROOT,check=True)
    changed=git('diff','--name-only',data['source_base'],'HEAD').splitlines()
    allowed={'README.md','docs/workflow/baseline.md','docs/workflow/batches/20261123-phase1.md','docs/workflow/reviews/20261123-phase1.md','docs/workflow/reviews/20261123-phase1-evidence.json','scripts/tests/console-render-probe.py','scripts/tests/phase1-risk-probe.py','scripts/tests/phase1-verify.py'}
    require(set(changed)==allowed,'提交范围与第一阶段任务不符')
    return {'scope_files':len(changed),'clean':True,'diff_check':'通过','mode':'同会话自审；人工结论见review.log'}

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--check',choices=['inventory','documents','reproduction','review'],required=True)
    p.add_argument('--inspect',type=Path)
    p.add_argument('--evidence-dir',type=Path)
    args=p.parse_args();data=read_json(DATA)
    if args.check=='inventory':
        if not args.inspect:p.error('inventory需要 --inspect')
        result=inventory(data,read_json(args.inspect))
    elif args.check=='documents':result=documents(data)
    elif args.check=='reproduction':
        if not args.evidence_dir:p.error('reproduction需要 --evidence-dir')
        result=reproduction(data,args.evidence_dir)
    else:result=review(data)
    print(json.dumps({'check':args.check,'sha':git('rev-parse','HEAD'),'status':'passed','details':result},ensure_ascii=False,indent=2))

if __name__=='__main__':main()
