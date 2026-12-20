"""实际加载并消费Jsoncheck补全；私有环境、合成变量/文件，不执行任何候选。"""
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
filename = '__jsoncheck_中文 空格;文件.json'
(root / filename).write_text('只作路径候选，不读取或执行', encoding='utf-8')
env = {'PATH': str(exe.parent) + os.pathsep + ('/usr/bin:/bin' if os.name != 'nt' else ''),
       'HOME': str(root), 'USERPROFILE': str(root), 'TEMP': str(root), 'TMP': str(root),
       'JSONCHECK_COMPLETION_SYNTHETIC': '不得输出的合成值', 'NO_COLOR': '1'}
if os.name == 'nt':
    env['SystemRoot'] = os.environ['SystemRoot']
rows = []
history = []
for name in ['completion', 'man', '--pretty.json']:
    (root / name).write_text('仅文件候选，不执行', encoding='utf-8')
cases = [
    ('shell枚举', ['--completion', 'zs'], ['zsh']),
    ('等号shell枚举', ['--completion=zs'], ['--completion=zsh']),
    ('根类型枚举', ['--expect-type', 'bo'], ['boolean']),
    ('等号根类型枚举', ['--expect-type=bo'], ['--expect-type=boolean']),
    ('JSONL枚举', ['--input-format', 'jsonl'], ['jsonl']),
    ('等号JSONL枚举', ['--input-format=jsonl'], ['--input-format=jsonl']),
    ('JSONL质量报告', ['--input-format=jsonl', '--qua'], ['--quality']),
    ('报告仅限JSONL', ['--input-format=json', '--qua'], []),
    ('报告可用规则文件', ['--quality', '--ru'], ['--rules']),
    ('规则与断言互斥', ['--quality', '--assert', '/ok', '--ru'], []),
    ('规则与根类型互斥', ['--quality', '--rules=rules.json', '--ex'], []),
    ('规则与重复键检查互斥', ['--quality', '--rules', 'rules.json', '--du'], []),
    ('报告限制样本', ['--quality', '--samp'], ['--sample-limit']),
    ('报告样本次数', ['--quality', '--sample-limit', '3', '--samp'], []),
    ('报告不取值', ['--quality', '--g'], []),
    ('报告不比较', ['--quality', '--base'], []),
    ('比较不建议报告', ['--baseline', 'before.json', '--qua'], []),
    ('报告只提示JSONL', ['--quality', '--input-format', 'j'], ['jsonl']),
    ('JSONL不建议美化', ['--input-format', 'jsonl', '--pr'], []),
    ('JSONL仍可取值', ['--input-format=jsonl', '--g'], ['--get']),
    ('比较结构', ['diff', 'a.json', 'b.json', '--str'], ['--structure']),
    ('比较子树', ['diff', '--structure', '--poi'], ['--pointer']),
    ('比较不建议断言', ['diff', '--structure', '--as'], []),
    ('比较不重复结构选项', ['diff', '--structure', '--str'], []),
    ('普通校验不建议比较', ['a.json', '--str'], []),
    ('断言可重复', ['--assert', '/name', '--as'], ['--assert']),
    ('取值不建议断言', ['--get', '/name', '--as'], []),
    ('美化不建议断言', ['--pretty', '--as'], []),
    ('断言不建议取值', ['--assert=/name', '--g'], []),
    ('断言不建议美化', ['--assert', '/name', '--pr'], []),
    ('美化不建议取值', ['--pretty', '--g'], []),
    ('未美化不建议排序', ['--so'], []),
    ('美化可排序', ['--pretty', '--so'], ['--sort-keys']),
    ('取值不建议美化', ['--get', '/ok', '--pr'], []),
    ('多文件不建议美化', ['first.json', 'second.json', '--pr'], []),
    ('校验文件后不建议文档', ['config.json', '--ma'], []),
    ('JSON报告不建议文档', ['--json', '--comp'], []),
    ('文档完成后仅帮助', ['--completion', 'bash', '--h'], ['--help']),
    ('man不建议JSON', ['--man', '--j'], []),
    ('普通文件completion', ['compl'], ['completion']),
    ('普通文件man', ['ma'], ['man']),
    ('普通文件减号消歧', ['--', '--pr'], ['--pretty.json']),
    ('Pointer不执行查询', ['--get', '/not-a-real-pointer'], []),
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
    script = root / ('jsoncheck-completion.' + ('ps1' if shell == 'pwsh' else shell))
    script.write_text(invoke([str(exe), '--completion', shell]), encoding='utf-8', newline='\n')
    if shell == 'bash':
        text = 'set -e\nsource ' + shlex.quote(str(script)) + '\ncomplete -p jsoncheck\n'
        queries = cases + [('文件路径保持原子', ['__jsoncheck_'], [filename]),
                           ('Readline等号格式', ['--input-format', '=', 'jsonl'], ['jsonl']),
                           ('Readline等号shell', ['--completion', '=', 'zs'], ['zsh'])]
        for i, (name, tokens, expected) in enumerate(queries):
            words = ['jsoncheck', *tokens]
            text += 'COMP_WORDS=(' + ' '.join(shlex.quote(x) for x in words) + '); COMP_CWORD=' + str(len(words)-1)
            text += '; COMPREPLY=(STALE); _jsoncheck_complete || :; printf "CASE ' + str(i) + '\\n"; printf "ITEM:%s\\n" "${COMPREPLY[@]}"; printf "END\\n"\n'
        driver = root / 'bash-driver.sh'
        driver.write_text(text, encoding='utf-8', newline='\n')
        out = invoke([path, '--noprofile', '--norc', str(driver)])
        (root / 'bash-output.txt').write_text(out, encoding='utf-8')
        sections = out.split('CASE ')[1:]
        assert len(sections) == len(queries), out
        record(shell, '原生注册', [out.splitlines()[0]], ['complete -o filenames -F _jsoncheck_complete jsoncheck'])
        for (name, tokens, expected), section in zip(queries, sections):
            record(shell, name, [x[5:] for x in section.splitlines() if x.startswith('ITEM:') and x != 'ITEM:'], expected)
    elif shell == 'pwsh':
        quote = lambda s: "'" + s.replace("'", "''") + "'"
        queries = [dict(name=name, text='jsoncheck ' + ' '.join(tokens)) for name, tokens, expected in cases]
        queries.append(dict(name='文件路径保持原子', text='jsoncheck __jsoncheck_'))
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
            if name in ('JSONL不建议美化', '取值不建议美化', '多文件不建议美化', '断言不建议美化'):
                # 公开原生补全零候选会回退宿主文件。有效负例仍要求没有--pretty选项，
                # 且此处只有可明确识别为文件的路径候选，不能把它冒充为选项建议。
                rows.append(dict(shell=shell, name=name + '（宿主文件回退）', actual=actual,
                                 shell_fallback=True, passed=len(actual) == 1 and
                                 actual[0].startswith(('./', '.\\')) and actual[0][2:] == '--pretty.json'))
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
            setup += r''';zstyle ':completion:*:parameters' extra-verbose yes;bindkey -e;KEYTIMEOUT=1;function _jsoncheck_capture(){zle -I;local -a parsed;parsed=( ${(z)BUFFER} );parsed=("${(@Q)parsed}");print -r -- "BUFFER:$BUFFER";print -r -- "WORDS:${(j:|:)parsed}";};zle -N _jsoncheck_capture;bindkey '^X' _jsoncheck_capture;print 'JSONCHECK_READY' ''' + '\n'
            os.write(fd, setup.encode())
            assert '\r\nJSONCHECK_READY\r\n' in read(2)
            for name, tokens, expected in cases:
                query = 'jsoncheck ' + ' '.join(tokens)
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
            query = 'jsoncheck __jsoncheck_'
            os.write(fd, (query + '\t').encode())
            read()
            os.write(fd, b'\x18')
            observed = read()
            parsed = re.findall(r'WORDS:([^\r\n]*)', observed)
            rows.append(dict(shell=shell, name='文件路径保持原子', observed=observed,
                             passed=any(value == '|'.join(['jsoncheck', filename]) for value in parsed)))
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
