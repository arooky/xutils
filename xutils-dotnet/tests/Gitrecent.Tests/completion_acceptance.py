"""实际加载并消费Gitrecent补全；私有环境、合成变量/文件，不执行任何候选。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import time
import sys

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('executable', type=Path)
p.add_argument('--fixtures', required=True, type=Path)
p.add_argument('--report', required=True, type=Path)
p.add_argument('--bash')
p.add_argument('--pwsh')
p.add_argument('--zsh')
p.add_argument('--zsh-functions')
a = p.parse_args()
exe = a.executable.resolve()
root = a.fixtures.resolve()
root.mkdir(parents=True, exist_ok=False)
filename = '__gitrecent_file_中文 空格;文件.txt'
(root / filename).write_text('只作路径候选，不读取或执行', encoding='utf-8')
(root / '.git').mkdir()
(root / 'subdir').mkdir()
(root / '__gitrecent_repo_中文 空格').mkdir()
for name in ['completion', 'man']:
    (root / name).mkdir()
(root / '--man').write_text('字面pathspec候选', encoding='utf-8')
env = {'PATH': str(exe.parent) + os.pathsep + ('/usr/bin:/bin' if os.name != 'nt' else ''),
       'HOME': str(root), 'USERPROFILE': str(root), 'TEMP': str(root), 'TMP': str(root),
       'GITRECENT_COMPLETION_SYNTHETIC': '不得输出的合成值', 'NO_COLOR': '1'}
if os.name == 'nt': env['SystemRoot'] = os.environ['SystemRoot']
rows = []
history = []
def incomplete(kind, error, trace):
    a.report.write_text(json.dumps(dict(executable=str(exe), completed=False, records=rows, transcript=history,
        unexpected_failure=dict(type=kind.__name__, reason=str(error))), ensure_ascii=False, indent=2), encoding='utf-8')
    sys.__excepthook__(kind, error, trace)
sys.excepthook = incomplete

cases = [
    ('历史文件清单', ['--files-o'], ['--files-only']),
    ('净变化打开改名', ['--net', '--ren'], ['--renames']),
    ('净变化按状态筛选', ['--net', '--sta'], ['--status']),
    ('暂存区', ['--stag'], ['--staged', '--staged-content']),
    ('指定仓库再读索引', ['--repo', 'subdir', '--sta'], ['--staged-content']),
    ('索引后指定仓库', ['--staged-content', 'a', '--re'], ['--repo']),
    ('索引与摘要互斥', ['--staged-content', 'a', '--js'], []),
    ('索引不猜工作树', ['--staged-content', 'not-in-index'], []),
    ('未暂存', ['--unst'], ['--unstaged']),
    ('未跟踪', ['--untr'], ['--untracked']),
    ('范围互斥', ['--unstaged', '--stag'], []),
    ('未跟踪不筛选状态', ['--untracked', '--sta'], []),
    ('状态候选值', ['--net', '--status', 'M'], ['M']),
    ('等号状态候选值', ['--net', '--status=D'], ['--status=D']),
    ('状态后排除文档', ['--net', '--status', 'M', '--ma'], []),
    ('现有普通文件', ['--files-only', '--exi'], ['--existing']),
    ('NUL清单', ['--files-only', '--ze'], ['--zero']),
    ('清单排除文档', ['--files-only', '--ma'], []),
    ('shell枚举', ['--completion', 'zs'], ['zsh']),
    ('等号shell枚举', ['--completion=zs'], ['--completion=zsh']),
    ('目录分组枚举', ['--group', 'di'], ['directory']),
    ('等号目录分组枚举', ['--group=di'], ['--group=directory']),
    ('days排除since', ['--days', '7', '--si'], []),
    ('since排除days', ['--since=yesterday', '--da'], []),
    ('业务选项排除文档', ['--limit', '2', '--comp'], []),
    ('JSON排除文档', ['--json', '--ma'], []),
    ('仓库后排除文档', ['subdir', '--comp'], []),
    ('man后仅帮助', ['--man', '--h'], ['--help']),
    ('补全后不建议业务', ['--completion', 'bash', '--li'], []),
    ('普通仓库completion', ['compl'], ['completion']),
    ('普通仓库man', ['ma'], ['man']),
    ('单位置仅目录非文件', ['__gitrecent_file_'], []),
    ('路径减号消歧', ['--', '--ma'], ['--man']),
    ('作者不猜变量', ['--author', 'not-a-name'], []),
    ('时间不猜文件', ['--since', 'not-a-time'], []),
    ('范围不执行Git', ['--range', 'not-a-ref'], []),
    ('扩展名不猜文件', ['--extensions', 'not-an-extension'], []),
    ('显式子目录回到仓库根路径', ['subdir', '--', '__gitrecent_file_'], [filename]),
    ('隐式仓库根路径', ['--', '__gitrecent_file_'], [filename]),
]


def invoke(command):
    child = subprocess.run(command, cwd=root, env=env, capture_output=True, timeout=30)
    assert child.returncode == 0 and not child.stderr, (command, child.returncode, child.stdout, child.stderr)
    return child.stdout.decode('utf-8-sig')


def record(shell, name, actual, expected):
    rows.append(dict(shell=shell, name=name, actual=actual, expected=expected,
                     passed=sorted(actual) == sorted(expected)))


initial_hash = hashlib.sha256(exe.read_bytes()).hexdigest()
for shell, path in [('bash', a.bash), ('pwsh', a.pwsh), ('zsh', a.zsh)]:
    if not path:
        continue
    script = root / ('gitrecent-completion.' + ('ps1' if shell == 'pwsh' else shell))
    script.write_text(invoke([str(exe), '--completion', shell]), encoding='utf-8', newline='\n')
    if shell == 'bash':
        text = 'set -e\nsource ' + shlex.quote(str(script)) + '\ncomplete -p gitrecent\n'
        queries = cases + [('文件路径保持原子', ['--', '__gitrecent_file_'], [filename]),
                           ('Readline等号分组', ['--group', '=', 'di'], ['directory']),
                           ('Readline等号shell', ['--completion', '=', 'zs'], ['zsh'])]
        for i, (name, tokens, expected) in enumerate(queries):
            words = ['gitrecent', *tokens]
            text += 'COMP_WORDS=(' + ' '.join(shlex.quote(x) for x in words) + '); COMP_CWORD=' + str(len(words)-1)
            text += '; COMPREPLY=(STALE); _gitrecent_complete || :; printf "CASE ' + str(i) + '\\n"; printf "ITEM:%s\\n" "${COMPREPLY[@]}"; printf "END\\n"\n'
        driver = root / 'bash-driver.sh'
        driver.write_text(text, encoding='utf-8', newline='\n')
        out = invoke([path, '--noprofile', '--norc', str(driver)])
        (root / 'bash-output.txt').write_text(out, encoding='utf-8')
        sections = out.split('CASE ')[1:]
        assert len(sections) == len(queries), out
        record(shell, '原生注册', [out.splitlines()[0]], ['complete -o filenames -F _gitrecent_complete gitrecent'])
        for (name, tokens, expected), section in zip(queries, sections):
            record(shell, name, [x[5:] for x in section.splitlines() if x.startswith('ITEM:') and x != 'ITEM:'], expected)
    elif shell == 'pwsh':
        quote = lambda s: "'" + s.replace("'", "''") + "'"
        queries = [dict(name=name, text='gitrecent ' + ' '.join(tokens)) for name, tokens, expected in cases]
        # 同一前缀在空目录内必须严格零候选，在上层则另外验证同名文件回退。
        queries.append(dict(name='状态后空目录排除手册', text='gitrecent --net --status M --ma', empty=True))
        queries.append(dict(name='空目录内排除手册', text='gitrecent --files-only --ma', empty=True))
        queries.append(dict(name='文件路径保持原子', text='gitrecent -- __gitrecent_file_'))
        data = root / 'queries.json'
        data.write_text(json.dumps(queries, ensure_ascii=False), encoding='utf-8')
        driver = root / 'pwsh-driver.ps1'
        driver.write_text("$ErrorActionPreference='Stop'\n[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)\n. " + quote(str(script)) + '\n$Error.Clear();$rows=@();foreach($q in (Get-Content -LiteralPath '
            + quote(str(data)) + ' -Raw|ConvertFrom-Json)){if($q.empty){Push-Location -LiteralPath subdir};try{$c=TabExpansion2 $q.text $q.text.Length;$rows+=@{name=$q.name;values=@($c.CompletionMatches|ForEach-Object CompletionText);types=@($c.CompletionMatches|ForEach-Object {$_.ResultType.ToString()})}}finally{if($q.empty){Pop-Location}}};'
            + "if($Error.Count){throw ($Error|Out-String)};ConvertTo-Json -InputObject $rows -Depth 5", encoding='utf-8')
        out = invoke([path, '-NoProfile', '-NonInteractive', '-File', str(driver)])
        (root / 'pwsh-output.json').write_text(out, encoding='utf-8')
        values = json.loads(out)
        assert len(values) == len(queries)
        for (name, tokens, expected), result in zip(cases, values):
            # 引号是PowerShell原生参数引用；安全解析字面量，不执行候选。
            actual = [x[1:-1].replace("''", "'") if x.startswith("'") and x.endswith("'") else x for x in result['values']]
            if name.startswith('普通仓库'):
                actual = [value[2:] if value.startswith(('./', '.\\')) else value for value in actual]
                actual = [value.rstrip('/\\') for value in actual]
            if name in ('清单排除文档', '状态后排除文档'):
                # 原生补全器的 ParameterValue 不能混同于 TabExpansion2 回退的 ProviderItem。
                rows.append(dict(shell=shell, name=name + '（宿主文件回退）', actual=actual, types=result['types'],
                    shell_fallback=bool(actual), passed=not actual or (len(actual) == 1
                        and actual[0] in ['./--man', '.\\--man'] and result['types'] == ['ProviderItem'])))
            elif name == 'JSON排除文档':
                rows.append(dict(shell=shell, name=name + '（宿主文件回退）', actual=actual,
                    shell_fallback=True, passed=not actual or len(actual) == 1 and actual[0] in ['./--man', '.\\--man']))
            elif name == '单位置仅目录非文件':
                # 原生API零候选时宿主可回退文件；这不属于生成脚本的目录建议。
                rows.append(dict(shell=shell, name=name + '（宿主文件回退）', actual=actual,
                    shell_fallback=True, passed=not actual or len(actual) == 1 and actual[0].endswith(filename)))
            else: record(shell, name, actual, expected)
        record(shell, '状态后空目录排除手册', values[-3]['values'], [])
        record(shell, '空目录内排除手册', values[-2]['values'], [])
        file_values = values[-1]['values']
        rows.append(dict(shell=shell, name='文件路径保持原子', actual=file_values,
                         passed=len(file_values) == 1 and file_values[0].startswith("'") and file_values[0].endswith("'") and filename in file_values[0]))
    else:
        import pty
        import select
        import signal
        home = root / 'zsh-home'
        home.mkdir()
        zroot = Path(path).resolve().parents[2]
        modules = [x for x in (zroot / 'usr/lib').glob('*/zsh/*') if x.is_dir()]
        (home / '.zshenv').write_text('module_path=(' + ' '.join(shlex.quote(str(x)) for x in modules) + ' $module_path)\n', encoding='utf-8')
        (home / '.zshrc').write_text("PROMPT='READY> '\n", encoding='utf-8')
        pid, fd = pty.fork()
        if pid == 0:
            os.chdir(root)
            os.execve(path, [path, '-d', '-i'], {**env, 'TERM': 'xterm-256color', 'ZDOTDIR': str(home)})

        def read(seconds=.3):
            until = time.monotonic() + seconds
            body = b''
            while time.monotonic() < until:
                ready, _, _ = select.select([fd], [], [], min(.05, max(.001, until-time.monotonic())))
                if ready:
                    try:
                        part = os.read(fd, 65536)
                    except OSError:
                        break
                    if not part:
                        break
                    body += part
            text = body.decode('utf-8', 'replace')
            history.append(text)
            return text

        try:
            read()
            dirs = [x for x in Path(a.zsh_functions).rglob('*') if x.is_dir()]
            setup = 'fpath=(' + ' '.join(shlex.quote(str(x)) for x in dirs) + ' $fpath);autoload -Uz compinit;compinit -D;source ' + shlex.quote(str(script))
            setup += r''';zstyle ':completion:*:parameters' extra-verbose yes;bindkey -e;KEYTIMEOUT=1;function _gitrecent_capture(){zle -I;local -a parsed;parsed=( ${(z)BUFFER} );parsed=("${(@Q)parsed}");print -r -- "BUFFER:$BUFFER";print -r -- "WORDS:${(j:|:)parsed}";};zle -N _gitrecent_capture;bindkey '^X' _gitrecent_capture;print 'GITRECENT_READY' ''' + '\n'
            os.write(fd, setup.encode())
            assert '\r\nGITRECENT_READY\r\n' in read(2)
            for name, tokens, expected in cases:
                query = 'gitrecent ' + ' '.join(tokens)
                os.write(fd, (query + '\t').encode())
                read()
                os.write(fd, b'\x18')
                observed = read()
                target = query if not expected else ' '.join(query.split(' ')[:-1] + [os.path.commonprefix(expected)])
                if name.startswith('普通仓库'): target += '/'
                if name in ('显式子目录回到仓库根路径', '隐式仓库根路径'): target = None
                buffers = re.findall(r'BUFFER:([^\r\n]*)', observed)
                rows.append(dict(shell=shell, name=name, query=query, expected=target, observed=observed,
                                 passed=(any(value.rstrip() == target.rstrip() for value in buffers) if target is not None else any(filename in value for value in re.findall(r'WORDS:([^\r\n]*)', observed)))))
                os.write(fd, b'\x03')
                read(.1)
            query = 'gitrecent -- __gitrecent_file_'
            os.write(fd, (query + '\t').encode())
            read()
            os.write(fd, b'\x18')
            observed = read()
            parsed = re.findall(r'WORDS:([^\r\n]*)', observed)
            rows.append(dict(shell=shell, name='文件路径保持原子', observed=observed,
                             passed=any(value == '|'.join(['gitrecent', '--', filename]) for value in parsed)))
        finally:
            try:
                os.write(fd, b'\x03exit\n')
            except OSError:
                pass
            until = time.monotonic() + 2
            while time.monotonic() < until:
                if os.waitpid(pid, os.WNOHANG)[0]:
                    break
                time.sleep(.05)
            else:
                os.kill(pid, signal.SIGKILL)
                os.waitpid(pid, 0)
            os.close(fd)
assert hashlib.sha256(exe.read_bytes()).hexdigest() == initial_hash
rows.append(dict(shell='all', name='补全不展示变量值', passed='不得输出的合成值' not in json.dumps(rows + history, ensure_ascii=False)))
result = dict(executable=str(exe), sha256=initial_hash, completed=True, records=rows, transcript=history,
              passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows))
a.report.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False, indent=2))
raise SystemExit(1 if not rows or result['failed'] else 0)
