"""实际加载并消费Kvx补全；私有环境、合成变量/文件，不执行任何候选。"""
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
filename = '__kvx_中文 空格;文件.json'
(root / filename).write_text('只作路径候选，不读取或执行', encoding='utf-8')
env = {'PATH': str(exe.parent) + os.pathsep + ('/usr/bin:/bin' if os.name != 'nt' else ''),
       'HOME': str(root), 'USERPROFILE': str(root), 'TEMP': str(root), 'TMP': str(root),
       'KVX_COMPLETION_SYNTHETIC': '不得输出的合成值', 'NO_COLOR': '1'}
if os.name == 'nt':
    env['SystemRoot'] = os.environ['SystemRoot']
rows = []
history = []
for name in ['completion', 'man', '--pretty.json']:
    (root / name).write_text('仅文件候选，不执行', encoding='utf-8')
cases = [
    ('模板检查命令', ['che'], ['check']),
    ('提供规则选项', ['check', '--ru'], ['--rules']),
    ('普通文件规则', ['check', '--rules', 'compl'], ['completion']),
    ('提供模板选项', ['check', '--tem'], ['--template']),
    ('普通文件模板', ['check', '--template', 'compl'], ['completion']),
    ('普通文件目标', ['check', '--template', 'one.env', 'compl'], ['completion']),
    ('空值选项', ['check', '--non'], ['--non-empty']),
    ('多余键选项', ['check', '--rej'], ['--reject-extra']),
    ('类型选项', ['check', '--ty'], ['--type']),
    ('检查不提供显示值', ['check', '--rev'], []),
    ('子命令', ['ins'], ['inspect']),
    ('shell枚举', ['completion', 'zs'], ['zsh']),
    ('format枚举', ['--format', 'to'], ['toml']),
    ('等号format枚举', ['get', '--format=ya'], ['--format=yaml']),
    ('命令后format', ['get', '--format', 'au'], ['auto']),
    ('section不当命令', ['get', '--section', 'inspect', '--fo'], ['--format']),
    ('get提供section', ['get', '--se'], ['--section']),
    ('diff提供仅比键', ['diff', '--ke'], ['--keys-only']),
    ('inspect不提供仅比键', ['inspect', '--ke'], []),
    ('inspect没有section', ['inspect', '--se'], []),
    ('工件拒format', ['man', '--fo'], []),
    ('工件拒JSON', ['completion', 'bash', '--j'], []),
    ('工件没有format值', ['man', '--format', 'to'], []),
    ('文件后仍有选项', ['inspect', 'one.env', '--j'], ['--json']),
    ('get键不读配置', ['get', 'one.env', 'unknownkey'], []),
    ('diff两个文件后', ['diff', 'one.env', 'two.env', 'nosuch'], []),
    ('普通文件减号消歧', ['inspect', '--', '--pr'], ['--pretty.json']),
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
    script = root / ('kvx-completion.' + ('ps1' if shell == 'pwsh' else shell))
    script.write_text(invoke([str(exe), 'completion', shell]), encoding='utf-8', newline='\n')
    if shell == 'bash':
        text = 'set -e\nsource ' + shlex.quote(str(script)) + '\ncomplete -p kvx\n'
        queries = cases + [('文件路径保持原子', ['inspect', '__kvx_'], [filename]),
                           ('Readline等号格式', ['--format', '=', 'to'], ['toml'])]
        for i, (name, tokens, expected) in enumerate(queries):
            words = ['kvx', *tokens]
            text += 'COMP_WORDS=(' + ' '.join(shlex.quote(x) for x in words) + '); COMP_CWORD=' + str(len(words)-1)
            text += '; COMPREPLY=(STALE); _kvx_complete || :; printf "CASE ' + str(i) + '\\n"; printf "ITEM:%s\\n" "${COMPREPLY[@]}"; printf "END\\n"\n'
        driver = root / 'bash-driver.sh'
        driver.write_text(text, encoding='utf-8', newline='\n')
        out = invoke([path, '--noprofile', '--norc', str(driver)])
        (root / 'bash-output.txt').write_text(out, encoding='utf-8')
        sections = out.split('CASE ')[1:]
        assert len(sections) == len(queries), out
        record(shell, '原生注册', [out.splitlines()[0]], ['complete -F _kvx_complete kvx'])
        for (name, tokens, expected), section in zip(queries, sections):
            record(shell, name, [x[5:] for x in section.splitlines() if x.startswith('ITEM:') and x != 'ITEM:'], expected)
    elif shell == 'pwsh':
        quote = lambda s: "'" + s.replace("'", "''") + "'"
        queries = [dict(name=name, text='kvx ' + ' '.join(tokens)) for name, tokens, expected in cases]
        queries.append(dict(name='文件路径保持原子', text='kvx inspect __kvx_'))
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
            if name.startswith('普通文件'):
                actual = [value[2:] if value.startswith(('./', '.\\')) else value for value in actual]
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
            setup += r''';zstyle ':completion:*:parameters' extra-verbose yes;bindkey -e;KEYTIMEOUT=1;function _kvx_capture(){zle -I;local -a parsed;parsed=( ${(z)BUFFER} );parsed=("${(@Q)parsed}");print -r -- "BUFFER:$BUFFER";print -r -- "WORDS:${(j:|:)parsed}";};zle -N _kvx_capture;bindkey '^X' _kvx_capture;print 'KVX_READY' ''' + '\n'
            os.write(fd, setup.encode())
            assert '\r\nKVX_READY\r\n' in read(2)
            for name, tokens, expected in cases:
                query = 'kvx ' + ' '.join(tokens)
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
            query = 'kvx inspect __kvx_'
            os.write(fd, (query + '\t').encode())
            read()
            os.write(fd, b'\x18')
            observed = read()
            parsed = re.findall(r'WORDS:([^\r\n]*)', observed)
            rows.append(dict(shell=shell, name='文件路径保持原子', observed=observed,
                             passed=any(value == '|'.join(['kvx', 'inspect', filename]) for value in parsed)))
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
print(json.dumps({k: result[k] for k in ['passed','failed']}))
raise SystemExit(1 if not rows or result['failed'] else 0)
