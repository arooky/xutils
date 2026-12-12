"""实际加载并消费Timex补全；私有环境、合成变量/文件，不执行任何候选。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import shutil
import time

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
filename = '__timex_中文 空格;文件.txt'
application = 'tmx_app_probe' + ('.exe' if os.name == 'nt' else '')
shutil.copy2(exe, root / application)
if os.name != 'nt': (root / application).chmod(0o755)
(root / filename).write_text('只作路径候选，不读取或执行', encoding='utf-8')
env = {'PATH': str(root) + os.pathsep + str(exe.parent) + os.pathsep + ('/usr/bin:/bin' if os.name != 'nt' else ''),
       'HOME': str(root), 'USERPROFILE': str(root), 'TEMP': str(root), 'TMP': str(root),
       'TIMEX_COMPLETION_SYNTHETIC': '不得输出的合成值', 'NO_COLOR': '1'}
if os.name == 'nt':
    env['SystemRoot'] = os.environ['SystemRoot']
    # Windows外部命令解析需要扩展名表；不继承用户自定义可执行类型。
    env['PATHEXT'] = '.COM;.EXE'
rows = []
history = []
cases = [
    ('建议丢弃子进程输出', ['--disc'], ['--discard-child-output']),
    ('建议分开保存子进程输出', ['--child'], ['--child-output-dir']),
    ('不建议同时保存', ['--discard-child-output', '--child'], []),
    ('不建议同时丢弃', ['--child-output-dir', '.', '--disc'], []),
    ('分隔后不建议隔离选项', ['--', 'child', '--disc'], []),
    ('runner选项', ['--ru'], ['--runs']),
    ('采样不建议固定轮次', ['--min-time', '1s', '--ru'], []),
    ('固定轮次不建议采样', ['--runs', '2', '--min'], []),
    ('shell枚举', ['--completion', 'zs'], ['zsh']),
    ('等号shell枚举', ['--completion=zs'], ['--completion=zsh']),
    ('文档完成后仅帮助', ['--completion', 'bash', '--h'], ['--help']),
    ('man不建议JSON', ['--man', '--j'], []),
    ('数值由用户输入', ['--runs', ''], []),
    ('时长由用户输入', ['--timeout', ''], []),
    ('等号数值不冒充选项', ['--runs=2'], []),
    ('显式分隔后外部命令', ['--', 'tmx_app_p'], [application]),
    ('隐式外部命令', ['tmx_app_p'], [application]),
    ('分隔后不建议runner', ['--', 'child', '--ru'], []),
    ('分隔后的completion是命令名', ['--', '--comp'], []),
    ('shell函数不能直接执行', ['--', 'tmx_builtin_p'], []),
    ('shell别名不能直接执行', ['--', 'tmx_alias_p'], []),
    ('旧隐式runner选项保持', ['child', '--ru'], ['--runs']),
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
    script = root / ('timex-completion.' + ('ps1' if shell == 'pwsh' else shell))
    script.write_text(invoke([str(exe), '--completion', shell]), encoding='utf-8', newline='\n')
    if shell == 'bash':
        text = 'set -e\nfunction tmx_builtin_probe(){ printf unsafe > MUST_NOT_RUN; }\nalias tmx_alias_probe=tmx_builtin_probe\nsource ' + shlex.quote(str(script)) + '\ncomplete -p timex\n'
        queries = cases + [('文件路径保持原子', ['--', 'child', '__timex_'], [filename]),
                           ('Readline等号shell', ['--completion', '=', 'zs'], ['zsh'])]
        for i, (name, tokens, expected) in enumerate(queries):
            words = ['timex', *tokens]
            text += 'COMP_WORDS=(' + ' '.join(shlex.quote(x) for x in words) + '); COMP_CWORD=' + str(len(words)-1)
            text += '; COMPREPLY=(STALE); _timex_complete || :; printf "CASE ' + str(i) + '\\n"; printf "ITEM:%s\\n" "${COMPREPLY[@]}"; printf "END\\n"\n'
        driver = root / 'bash-driver.sh'
        driver.write_text(text, encoding='utf-8', newline='\n')
        out = invoke([path, '--noprofile', '--norc', str(driver)])
        (root / 'bash-output.txt').write_text(out, encoding='utf-8')
        sections = out.split('CASE ')[1:]
        assert len(sections) == len(queries), out
        record(shell, '原生注册', [out.splitlines()[0]], ['complete -o filenames -F _timex_complete timex'])
        for (name, tokens, expected), section in zip(queries, sections):
            record(shell, name, [x[5:] for x in section.splitlines() if x.startswith('ITEM:') and x != 'ITEM:'], expected)
    elif shell == 'pwsh':
        quote = lambda s: "'" + s.replace("'", "''") + "'"
        queries = [dict(name=name, text='timex ' + ' '.join(tokens)) for name, tokens, expected in cases]

        queries.append(dict(name='文件路径保持原子', text='timex -- child __timex_'))
        data = root / 'queries.json'
        data.write_text(json.dumps(queries, ensure_ascii=False), encoding='utf-8')
        driver = root / 'pwsh-driver.ps1'
        driver.write_text("$ErrorActionPreference='Stop'\nfunction global:tmx_builtin_probe { Set-Content -LiteralPath MUST_NOT_RUN -Value unsafe };Set-Alias tmx_alias_probe tmx_builtin_probe\n. " + quote(str(script)) + '\n$Error.Clear();$rows=@();foreach($q in (Get-Content -LiteralPath '
            + quote(str(data)) + ' -Raw|ConvertFrom-Json)){$c=TabExpansion2 $q.text $q.text.Length;$rows+=@{name=$q.name;values=@($c.CompletionMatches|ForEach-Object CompletionText)}};'
            + "if($Error.Count){throw ($Error|Out-String)};ConvertTo-Json -InputObject $rows -Depth 5", encoding='utf-8')
        out = invoke([path, '-NoProfile', '-NonInteractive', '-File', str(driver)])
        (root / 'pwsh-output.json').write_text(out, encoding='utf-8')
        values = json.loads(out)
        assert len(values) == len(queries)
        for (name, tokens, expected), result in zip(cases, values):
            # 引号是PowerShell原生参数引用；安全解析字面量，不执行候选。
            actual = [x[1:-1].replace("''", "'") if x.startswith("'") and x.endswith("'") else x for x in result['values']]
            if name in ('数值由用户输入', '时长由用户输入'):
                # PowerShell原生补全公开API将零候选回退为文件补全。
                # 不使用异常/null/空候选骗过宿主，也不将宿主行为算为本工具候选。
                rows.append(dict(shell=shell, name=name + '（宿主文件回退）', actual=actual,
                                 shell_fallback=True,
                                 passed=any(filename in value for value in actual) and
                                 all(not value.startswith('--') for value in actual)))
            else:
                record(shell, name, actual, expected)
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
            setup += r''';function tmx_builtin_probe(){print unsafe > MUST_NOT_RUN;};alias tmx_alias_probe=tmx_builtin_probe;zstyle ':completion:*:parameters' extra-verbose yes;bindkey -e;KEYTIMEOUT=1;function _timex_capture(){zle -I;local -a parsed;parsed=( ${(z)BUFFER} );parsed=("${(@Q)parsed}");print -r -- "BUFFER:$BUFFER";print -r -- "WORDS:${(j:|:)parsed}";};zle -N _timex_capture;bindkey '^X' _timex_capture;print 'TIMEX_READY' ''' + '\n'
            os.write(fd, setup.encode())
            assert '\r\nTIMEX_READY\r\n' in read(2)
            for name, tokens, expected in cases:
                query = 'timex ' + ' '.join(tokens)
                os.write(fd, (query + '\t').encode())
                read()
                os.write(fd, b'\x18')
                observed = read()
                target = query if not expected else ' '.join(query.split(' ')[:-1] + expected)
                buffers = re.findall(r'BUFFER:([^\r\n]*)', observed)
                rows.append(dict(shell=shell, name=name, query=query, expected=target, observed=observed,
                                 passed=any(value.rstrip() == target.rstrip() for value in buffers)))
                os.write(fd, b'\x03')
                read(.1)
            query = 'timex -- child __timex_'
            os.write(fd, (query + '\t').encode())
            read()
            os.write(fd, b'\x18')
            observed = read()
            parsed = re.findall(r'WORDS:([^\r\n]*)', observed)
            rows.append(dict(shell=shell, name='文件路径保持原子', observed=observed,
                             passed=any(value == '|'.join(['timex', '--', 'child', filename]) for value in parsed)))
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
rows.append(dict(shell='all', name='未执行补全函数或别名', passed=not (root/'MUST_NOT_RUN').exists()))
result = dict(executable=str(exe), sha256=initial_hash, records=rows, transcript=history,
              passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows))
a.report.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False, indent=2))
raise SystemExit(1 if not rows or result['failed'] else 0)
