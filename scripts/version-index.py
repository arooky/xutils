"""F09 仓库当前版本索引检查；读取指定 Git 提交，不写运行态、不构建产品。"""
import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import re
import subprocess
import sys


TOOLS = frozenset('diffline dnsx driftx emptyx encx envx exitx gitrecent gitwhy hashx headx jsoncheck kvx linex logx newerx ownx pathx pidofx portcheck proctree recentx retryx runx sizex timex urlx waitx watchfile whichx'.split())


def render_baseline(rows):
    """生成兼容的八列当前表草稿；不改写 baseline 或历史，不提升验收等级。"""
    lines = ['## 版本与本地集成（当前交付索引）', '',
             '| 工具 | 技术栈 | 源码版本及来源 | 设计版本 | 首页引用版本 | 本地附注标签 | 目标提交 | 已合入基线 |',
             '|---|---|---|---|---|---|---|---|']
    stacks = {'dotnet': 'C#', 'go': 'Go', 'cpp': 'C++'}
    for row in sorted(rows, key=lambda r: r['tool']):
        source = f"[{row['effectiveVersion']}](../../{row['effectiveSource']})"
        design = f"[{row['designVersion']}](../tools/{row['tool']}.md)"
        cells = [row['tool'], stacks.get(row['stack'], row['stack']), source, design,
                 row['readmeVersion'], f"`{row['tag']}`", f"`{row['tagCommit']}`",
                 '是' if row.get('mergedIntoMaster') else '否']
        lines.append('| ' + ' | '.join(str(cell) for cell in cells) + ' |')
    return '\n'.join(lines) + '\n'


def baseline_issues(text, rows):
    """只检查明确命名的当前表；后面的历史版本不参与当前比较。"""
    section = re.search(r'^## 版本与本地集成（当前交付索引）\s*\n(.*?)(?=^###? |\Z)', text, re.M | re.S)
    if not section:
        return ['缺少当前交付索引表']
    lines = section[1].splitlines()
    issues = []
    for row in rows:
        matches = [line for line in lines if re.match(r'^\|\s*' + re.escape(row['tool']) + r'\s*\|', line)]
        if len(matches) != 1:
            issues.append(f"{row['tool']}：当前索引行缺失或重复")
            continue
        cells = [x.strip() for x in matches[0].strip('|').split('|')]
        if len(cells) != 8:
            issues.append(f"{row['tool']}：当前索引列数无效")
            continue
        versions = [re.search(r'(?<!\d)(\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?)', cells[i]) for i in (2, 3, 4)]
        if any(not v or v[1] != row['effectiveVersion'] for v in versions):
            issues.append(f"{row['tool']}：当前索引版本缺失或漂移")
        if cells[7] != ('是' if row.get('mergedIntoMaster') else '否'):
            issues.append(f"{row['tool']}：当前索引合入状态不一致")
        if cells[5].strip('`') != row['tag'] or cells[6].strip('`') != row['tagCommit']:
            issues.append(f"{row['tool']}：当前索引标签或目标提交不一致")
    table_names = [re.match(r'^\|\s*([a-z][a-z0-9]*)\s*\|', line)[1] for line in lines if re.match(r'^\|\s*([a-z][a-z0-9]*)\s*\|', line)]
    if set(table_names) != {r['tool'] for r in rows}:
        issues.append('当前索引工具集合不一致')
    return issues


def audit(repo, ref, pwsh, scope='full'):
    if scope not in ('full', 'source'):
        raise ValueError('未知版本索引范围')
    script = Path(__file__).with_name('agent-workflow.ps1')
    command = [pwsh, '-NoProfile', '-File', str(script), '-Action', 'Inspect', '-InspectScope', 'versions', '-RepoRoot', str(repo), '-Ref', ref]
    result = subprocess.run(command, capture_output=True, timeout=120)
    if result.returncode:
        raise RuntimeError(result.stderr.decode('utf-8', errors='replace'))
    inventory = json.loads(result.stdout.decode('utf-8-sig'))
    rows = inventory['tools']
    if scope == 'source':
        # 使用Inspect的同一解析事实和源码阶段诊断，不复制版本解析、不按中文错误文本过滤。
        if any(not isinstance(row.get('sourceIssues'), list) for row in rows):
            raise ValueError('Inspect缺少显式源码阶段诊断，拒绝冒称source检查通过')
        rows = [dict(row, issues=row['sourceIssues'],
                     observedFullIndexIssues=row['issues']) for row in rows]
    issues = [f"{r['tool']}：{issue}" for r in rows for issue in r['issues']]
    if len(rows) != len(TOOLS) or {r['tool'] for r in rows} != TOOLS:
        issues.append('仓库必须恰好包含约定的30个工具')
    if scope == 'full':
        baseline = subprocess.run(['git', '-C', str(repo), 'show', inventory['commit'] + ':docs/workflow/baseline.md'], capture_output=True, timeout=30)
        if baseline.returncode:
            issues.append('无法读取交付基线')
        else:
            issues += baseline_issues(baseline.stdout.decode('utf-8-sig'), rows)
    return {'schemaVersion': 1, 'capturedAt': datetime.now(timezone.utc).isoformat(), 'commit': inventory['commit'],
            'masterCommit': inventory['masterCommit'], 'command': command, 'tools': rows,
            'scope': scope, 'certificationScope': 'source-consistency-only' if scope == 'source' else 'repository-version-index',
            'checks': {'sourceConsistency': True, 'localTagsAndMaster': scope == 'full', 'deliveryBaseline': scope == 'full'},
            'fullIndexCertified': scope == 'full' and not issues, 'productDeliveryCertified': False,
            'buildConstantSources': [{'tool': row['tool'], 'source': source['path'], 'derivedFrom': source.get('derivedFrom'),
                                      'generator': source.get('generator'), 'verified': source.get('verified')}
                                     for row in rows for source in row.get('versionSources', [])
                                     if source.get('derivation') == 'build-constant'],
            'issues': issues, 'ok': not issues,
            'limitations': (['仅校验当前30工具源码/设计/README/备用声明；未认证标签、master交付关系或交付表',
                             '工具中的observedFullIndexIssues仅为Inspect观察值，不构成本范围认证'] if scope == 'source' else []) +
                            ['源码与当前交付索引核对不等于产品重验收', '标签存在不等于远端Release或安装来源已确认']}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--repo', type=Path, default=Path('.'))
    p.add_argument('--ref', default='HEAD')
    p.add_argument('--pwsh', default='pwsh')
    p.add_argument('--output', type=Path, required=True)
    p.add_argument('--scope', choices=('full', 'source'), default='full', help='默认完整索引；source仅认证源码版本一致性')
    p.add_argument('--render-baseline', type=Path, help='另存八列当前表草稿，不改写历史；输出必须不存在')
    a = p.parse_args()
    if a.scope == 'source' and a.render_baseline:
        p.error('source范围不能生成未认证的完整交付表')
    report = audit(a.repo.resolve(), a.ref, a.pwsh, a.scope)
    a.output.parent.mkdir(parents=True, exist_ok=True)
    with a.output.open('x', encoding='utf-8') as f:
        json.dump(report, f, ensure_ascii=False, indent=2)
    if a.render_baseline:
        if any(row['issues'] for row in report['tools']):
            raise RuntimeError('源码/设计/标签未核实，拒绝生成当前表')
        a.render_baseline.parent.mkdir(parents=True, exist_ok=True)
        with a.render_baseline.open('x', encoding='utf-8') as f:
            f.write(render_baseline(report['tools']))
    print(json.dumps({'ok': report['ok'], 'scope': report['scope'], 'fullIndexCertified': report['fullIndexCertified'],
                      'commit': report['commit'], 'tools': len(report['tools']), 'issues': report['issues']}, ensure_ascii=False))
    return 0 if report['ok'] else 1


if __name__ == '__main__':
    sys.exit(main())
