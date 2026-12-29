"""从指定的可信安装目录核对根帮助和非法选项。只读取示例文本，不执行其中的命令。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import unicodedata


CHINESE = re.compile(r'[\u3400-\u9fff]')
ENGLISH_HEADING = re.compile(
    r'^\s*(?:usage|description|options|arguments|positionals|commands|subcommands|examples)'
    r'\s*[:：]', re.I)
FIXTURE = re.compile(r'(?i)samples[/\\]fixtures(?:[/\\]|$)')
SHORT_HELP = {
    # 与对照表的首例一起覆盖两条命令。这里只核对文本，工具自身的测试负责执行。
    'logx': ('echo "connection refused" | logx --stats -q -', ('跳过空行', '敏感')),
    'jsoncheck': ('jsoncheck --get /name config.json', ('空行', '敏感')),
    'runx': ('runx --dry-run -- runx --version', ('秘密', '子进程失败')),
    'gitrecent': ('gitrecent --limit 5 -- README.md', ('磁盘内容', '暂存版本', '敏感')),
}


def width(line):
    """估算单行显示列数。制表位每 8 列一个，按已占用的列推进。"""
    columns = 0
    for ch in line:
        if ch == '\t':
            columns += 8 - columns % 8
        elif not unicodedata.combining(ch):
            columns += 2 if unicodedata.east_asian_width(ch) in 'WF' else 1
    return columns


def inspect_help(tool, text, example, limit):
    """示例来自人工核对的清单，不将用法占位符、说明或命令名的子串计为示例。"""
    if not example or not re.search(r'(?<![\w.-])' + re.escape(tool) + r'(?=\s|$)', example):
        raise ValueError(f'{tool} 的示例缺少命令名')
    lines = text.splitlines()
    errors = []
    if not CHINESE.search('\n'.join(lines[:5])):
        errors.append('开头没有中文说明')
    if any(ENGLISH_HEADING.match(line) for line in lines):
        errors.append('存在英文栏目标题')
    if '--help' not in text:
        errors.append('缺少帮助选项')
    if FIXTURE.search(example):
        errors.append('首例依赖仓库样本')
    # 支持管道开头、终端标签和行末的说明，拒绝仅匹配更长命令的前缀。
    match = re.compile(r'^\s*(?:终端\s*[AB甲乙一二12]\s*[:：]\s*)?' +
                       re.escape(example.strip()) + r'(?:\s+#.*|\s{2,}\S.*|\s*)$')
    first = next((i for i, line in enumerate(lines, 1) if match.fullmatch(line)), None)
    columns = [width(s) for s in lines]
    if first is None:
        errors.append('找不到指定的示例命令')
    elif first > limit:
        errors.append(f'示例在第 {first} 行，目标为前 {limit} 行')
    return dict(lines=len(lines), exampleLine=first, example=example,
                exampleWidth=width(example), maxWidth=max(columns, default=0),
                rowsToExample={str(n): sum(max(1, (c+n-1)//n) for c in columns[:first])
                               for n in (60, 80, 120)} if first else {}, errors=errors)


def inspect_short(tool, text, full):
    example, risks = SHORT_HELP[tool]
    lines = text.splitlines()
    errors = []
    if not lines or tool not in lines[0] or not CHINESE.search(lines[0]):
        errors.append('首行缺少命令或中文用途')
    if len(lines) > 23 or any(width(line) > 60 for line in lines):
        errors.append('短帮助超过 60 列或 23 行')
    if example not in {line.strip() for line in lines}:
        errors.append('短帮助缺少另一条示例')
    if any(word not in text for word in risks):
        errors.append('短帮助缺少风险提示')
    if tool + ' --help' not in text:
        errors.append('短帮助缺少完整帮助命令')
    if text.strip() == full.strip() or '退出码' not in full or '选项' not in full:
        errors.append('完整帮助缺少独立的选项或退出码说明')
    return errors


def probe(program, option, work):
    command = [str(program), option]
    result = subprocess.run(command, cwd=work, env={**os.environ, 'NO_COLOR': '1'},
                            stdin=subprocess.DEVNULL, capture_output=True, timeout=15)
    out = result.stdout.decode('utf-8')
    err = result.stderr.decode('utf-8')
    bad = option == '--xutils-unknown-option'
    errors = []
    if result.returncode != (2 if bad else 0):
        errors.append(f'{option} 返回 {result.returncode}')
    if (out if bad else err):
        errors.append(f'{option} 的标准流分离错误')
    if any(mark in out + err for mark in ('\ufffd', '\x1b', '\x00')):
        errors.append(f'{option} 包含替代字符、颜色转义或空字节')
    if bad and not CHINESE.search(err):
        errors.append('参数错误没有中文说明')
    return dict(args=[option], exitCode=result.returncode, stdout=out, stderr=err,
                errors=errors)


def run(folder, plan, work, limit):
    if not isinstance(plan, dict) or not plan:
        raise ValueError('需要非空的工具与首例对照表')
    reports = {}
    for tool, example in plan.items():
        if not re.fullmatch('[a-z][a-z0-9]*', tool) or not isinstance(example, str):
            raise ValueError('工具名或命令格式错误')
        exe = folder / (tool + ('.exe' if os.name == 'nt' else ''))
        if not exe.is_file() or exe.is_symlink() or exe.resolve().parent != folder:
            raise ValueError(f'{tool} 程序不存在或指向目录外')
        details = reports[tool] = dict(sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
                                       errors=[], probes=[])
        for flag in ('-h', '--help', '--xutils-unknown-option'):
            result = probe(exe, flag, work)
            details['probes'].append(result)
            details['errors'].extend(result['errors'])
            if flag != '--xutils-unknown-option':
                metrics = inspect_help(tool, result['stdout'], example, limit)
                result['metrics'] = metrics
                details['errors'].extend(f'{flag} {s}' for s in metrics['errors'])
        if tool in SHORT_HELP:
            short, full = (p['stdout'] for p in details['probes'][:2])
            details['errors'].extend(inspect_short(tool, short, full))
    return reports


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--bin', required=True, type=Path, help='可信的程序目录')
    ap.add_argument('--plan', required=True, type=Path, help='工具名到首条例子的 UTF-8 JSON 对象')
    ap.add_argument('--output', required=True, type=Path, help='新建的原始结果文件')
    ap.add_argument('--limit', default=15, type=int, help='示例目标行数，默认 15')
    args = ap.parse_args()
    plan = json.loads(args.plan.read_text(encoding='utf-8-sig'))
    if args.output.exists() or args.limit < 1:
        ap.error('结果文件必须不存在，行数需为正数')
    with tempfile.TemporaryDirectory(prefix='xutils-日常 ') as cwd:
        reports = run(args.bin.resolve(strict=True), plan, cwd, args.limit)
    with args.output.open('x', encoding='utf-8') as f:
        json.dump(reports, f, indent=2, ensure_ascii=False)
        f.write('\n')
    failures = {k: v['errors'] for k, v in reports.items() if v['errors']}
    for tool, errors in failures.items():
        print(tool, '、'.join(errors))
    print(f'已核对 {len(reports)} 个工具，{len(failures)} 个需复查')
    return int(bool(failures))


if __name__ == '__main__':
    raise SystemExit(main())
