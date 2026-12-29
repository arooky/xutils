"""实际加载并消费Envx补全；私有环境、合成变量/文件，不执行任何候选。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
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
filename = '__envx_中文 空格;文件.env'
(root / filename).write_text('只作路径候选，不读取或执行', encoding='utf-8')
env = {'PATH': str(exe.parent) + os.pathsep + ('/usr/bin:/bin' if os.name != 'nt' else ''),
       'HOME': str(root), 'USERPROFILE': str(root), 'TEMP': str(root), 'TMP': str(root),
       'ENVX_COMPLETION_SYNTHETIC': '不得输出的合成值', 'NO_COLOR': '1'}
if os.name == 'nt':
    env['SystemRoot'] = os.environ['SystemRoot']
rows = []
history = []
cases = [
    ('shell枚举', ['--completion', 'zs'], ['zsh']),
    ('目标枚举', ['--target', 'pro'], ['process']),
    ('目标等号枚举', ['--target=pro'], ['--target=process']),
    ('列出值', ['--rev'], ['--reveal']),
    ('文件列出值', ['--file', 'example.env', '--rev'], ['--reveal']),
    ('检查隐藏列出值', ['--check', '--rev'], []),
    ('查询隐藏列出值', ['PATH', '--rev'], []),
    ('拆分隐藏列出值', ['--split', '--rev'], []),
    ('列出值隐藏检查', ['--reveal', '--che'], []),
    ('列出值隐藏拆分', ['--reveal', '--spl'], []),
    ('列出值不建议位置名称', ['--reveal', 'ENVX_C'], []),
    ('检查选项', ['--che'], ['--check']),
    ('要求非空', ['--check', '--non-e'], ['--non-empty']),
    ('检查名称清单', ['--check', '--nam'], ['--names-from']),
    ('配置不建议清单', ['--check', '--file', 'example.env', '--nam'], []),
    ('位置名称不混入清单', ['--check', 'PATH', '--nam'], []),
    ('清单不建议配置', ['--check', '--names-from', 'example.txt', '--fil'], []),
    ('清单不建议目标', ['--check', '--names-from=example.txt', '--tar'], []),
    ('清单不建议位置名称', ['--check', '--names-from', '-', 'ENVX_C'], []),
    ('检查隐藏拆分', ['--check', '--spl'], []),
    ('拆分隐藏检查', ['--split', '--che'], []),
    ('检查可补第二名', ['--check', 'PATH', 'ENVX_C'], ['ENVX_COMPLETION_SYNTHETIC']),
    ('配置检查不推荐进程名', ['--check', '--file', 'example.env', 'PATH', 'ENVX_C'], []),
    ('查询选项', ['--spl'], ['--split']),
    ('文档完成后仅帮助', ['--completion', 'bash', '--h'], ['--help']),
    ('man不建议查询', ['--man', '--j'], []),
    ('变量名不含值', ['ENVX_C'], ['ENVX_COMPLETION_SYNTHETIC']),
    ('process目标可补变量', ['--target', 'process', '--no-color', 'ENVX_C'], ['ENVX_COMPLETION_SYNTHETIC']),
    ('user目标不混入process', ['--target', 'user', '--no-color', 'ENVX_C'], []),
    ('machine目标不混入process', ['--target=machine', '--no-color', 'ENVX_C'], []),
    ('配置模式不混入process', ['--file', 'example.env', '--no-color', 'ENVX_C'], []),
    ('文件值不是文档开关', ['--file=--man', '--no-color', '--spl'], ['--split']),
    ('终止选项后不补flag', ['--', '--spl'], []),
    ('名称已完成不再补第二名', ['ENVX_COMPLETION_SYNTHETIC', 'ENVX_C'], []),
    ('文件模式隐藏目标', ['--file', 'example.env', '--tar'], []),
    ('目标模式隐藏文件', ['--target', 'process', '--fi'], []),
    ('查询模式隐藏文档', ['--json', '--ma'], []),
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
    script = root / ('envx-completion.' + ('ps1' if shell == 'pwsh' else shell))
    script.write_text(invoke([str(exe), '--completion', shell]), encoding='utf-8', newline='\n')
    if shell == 'bash':
        text = 'set -e\nsource ' + shlex.quote(str(script)) + '\ncomplete -p envx\n'
        queries = cases + [('名称清单路径保持原子', ['--check', '--names-from', '__envx_'], [filename]),
                           ('文件路径保持原子', ['--file', '__envx_'], [filename]),
                           ('Readline等号切词', ['--target', '=', 'pro'], ['process']),
                           ('Readline等号目标状态', ['--target', '=', 'user', '--no-color', 'ENVX_C'], []),
                           ('Readline等号文件路径', ['--file', '=', '__envx_'], [filename])]
        for i, (name, tokens, expected) in enumerate(queries):
            words = ['envx', *tokens]
            text += 'COMP_WORDS=(' + ' '.join(shlex.quote(x) for x in words) + '); COMP_CWORD=' + str(len(words)-1)
            text += '; COMPREPLY=(STALE); _envx_complete || :; printf "CASE ' + str(i) + '\\n"; printf "ITEM:%s\\n" "${COMPREPLY[@]}"; printf "END\\n"\n'
        driver = root / 'bash-driver.sh'
        driver.write_text(text, encoding='utf-8', newline='\n')
        out = invoke([path, '--noprofile', '--norc', str(driver)])
        (root / 'bash-output.txt').write_text(out, encoding='utf-8')
        sections = out.split('CASE ')[1:]
        assert len(sections) == len(queries), out
        record(shell, '原生注册', [out.splitlines()[0]], ['complete -o filenames -F _envx_complete envx'])
        for (name, tokens, expected), section in zip(queries, sections):
            record(shell, name, [x[5:] for x in section.splitlines() if x.startswith('ITEM:') and x != 'ITEM:'], expected)
    elif shell == 'pwsh':
        quote = lambda s: "'" + s.replace("'", "''") + "'"
        queries = [dict(name=name, text='envx ' + ' '.join(tokens)) for name, tokens, expected in cases]
        queries.append(dict(name='引用目标值', text="envx --target 'user' --no-color ENVX_C"))
        queries.append(dict(name='文件路径保持原子', text='envx --file __envx_'))
        data = root / 'queries.json'
        data.write_text(json.dumps(queries, ensure_ascii=False), encoding='utf-8')
        driver = root / 'pwsh-driver.ps1'
        driver.write_text("$ErrorActionPreference='Stop'\n. " + quote(str(script)) + '\n$Error.Clear();$rows=@();foreach($q in (Get-Content -LiteralPath '
            + quote(str(data)) + ' -Raw|ConvertFrom-Json)){$c=TabExpansion2 $q.text $q.text.Length;$rows+=@{name=$q.name;values=@($c.CompletionMatches|ForEach-Object CompletionText)}};'
            + "if($Error.Count){throw ($Error|Out-String)};ConvertTo-Json -InputObject $rows -Depth 5", encoding='utf-8')
        out = invoke([path, '-NoProfile', '-NonInteractive', '-File', str(driver)])
        (root / 'pwsh-output.json').write_text(out, encoding='utf-8')
        values = json.loads(out)
        assert len(values) == len(queries)
        for (name, tokens, expected), result in zip(cases, values):
            # 引号是PowerShell原生参数引用；安全解析字面量，不执行候选。
            actual = [x[1:-1].replace("''", "'") if x.startswith("'") and x.endswith("'") else x for x in result['values']]
            record(shell, name, actual, expected)
        record(shell, '引用目标值', values[-2]['values'], [])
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
            setup += r''';zstyle ':completion:*:parameters' extra-verbose yes;bindkey -e;KEYTIMEOUT=1;function _envx_capture(){zle -I;local -a parsed;parsed=( ${(z)BUFFER} );parsed=("${(@Q)parsed}");print -r -- "BUFFER:$BUFFER";print -r -- "WORDS:${(j:|:)parsed}";};zle -N _envx_capture;bindkey '^X' _envx_capture;print 'ENVX_READY' ''' + '\n'
            os.write(fd, setup.encode())
            assert '\r\nENVX_READY\r\n' in read(2)
            for name, tokens, expected in cases:
                query = 'envx ' + ' '.join(tokens)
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
            query = 'envx --file __envx_'
            os.write(fd, (query + '\t').encode())
            read()
            os.write(fd, b'\x18')
            observed = read()
            parsed = re.findall(r'WORDS:([^\r\n]*)', observed)
            rows.append(dict(shell=shell, name='文件路径保持原子', observed=observed,
                             passed=any(value == '|'.join(['envx', '--file', filename]) for value in parsed)))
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
result = dict(executable=str(exe), sha256=initial_hash, records=rows, transcript=history,
              passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows))
a.report.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False, indent=2))
raise SystemExit(1 if not rows or result['failed'] else 0)
