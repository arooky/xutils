"""实际加载并消费Runx补全；私有环境、合成变量/文件，不执行任何候选。"""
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
filename = '__runx_file_中文 空格;文件.txt'
(root / filename).write_text('只作路径候选，不读取或执行', encoding='utf-8')
(root / '.git').mkdir()
(root / 'subdir').mkdir()
(root / '__runx_repo_中文 空格').mkdir()
for name in ['completion', 'man']:
    (root / name).mkdir()
(root / '--man').write_text('字面pathspec候选', encoding='utf-8')
env = {'PATH': str(exe.parent) + os.pathsep + ('/usr/bin:/bin' if os.name != 'nt' else ''),
       'HOME': str(root), 'USERPROFILE': str(root), 'TEMP': str(root), 'TMP': str(root),
       'RUNX_COMPLETION_SYNTHETIC': '不得输出的合成值', 'NO_COLOR': '1'}
if os.name == 'nt': env['SystemRoot'] = os.environ['SystemRoot']
rows = []
history = []
def incomplete(kind, error, trace):
    a.report.write_text(json.dumps(dict(executable=str(exe), completed=False, records=rows, transcript=history,
        unexpected_failure=dict(type=kind.__name__, reason=str(error))), ensure_ascii=False, indent=2), encoding='utf-8')
    sys.__excepthook__(kind, error, trace)
sys.excepthook = incomplete

cases = [
    ('shell枚举', ['--completion', 'zs'], ['zsh']),
    ('等号shell枚举', ['--completion=zs'], ['--completion=zsh']),
    ('流枚举', ['output','record','--stream','stde'], ['stderr']),
    ('等号流枚举', ['output','record','--stream=stdo'], ['--stream=stdout']),
    ('根子命令', ['sho'], ['show']),
    ('比较子命令', ['compa'], ['compare']),
    ('比较选项', ['compare','before','after','--te'], ['--text-diff']),
    ('首差字节偏移', ['compare','before','after','--by'], ['--byte-diff']),
    ('比较环境报告', ['compare','before','after','--drift-r'], ['--drift-report']),
    ('比较前次查找', ['compare','--which-b'], ['--which-before']),
    ('比较后次查找', ['compare','--which-a'], ['--which-after']),
    ('诊断文件路径', ['compare','before','after','--drift-report','__runx_file_'], [filename]),
    ('比较第二个目录', ['compare','before','__runx_repo_'], ['__runx_repo_中文 空格']),
    ('比较两个目录已齐', ['compare','before','after','__runx_repo_'], []),
    ('show选项', ['show','record','--tail'], ['--tail-bytes']),
    ('output选项', ['output','record','--ra'], ['--raw']),
    ('show无output选项', ['show','record','--ra'], []),
    ('数字不猜值', ['--timeout','not-a-number'], []),
    ('子进程参数不补runx', ['--','dotnet','--tai'], []),
    ('目录原子路径', ['output','__runx_repo_'], ['__runx_repo_中文 空格']),
    ('已有目录不再建议', ['output','record','__runx_repo_'], []),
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
    script = root / ('runx-completion.' + ('ps1' if shell == 'pwsh' else shell))
    script.write_text(invoke([str(exe), '--completion', shell]), encoding='utf-8', newline='\n')
    if shell == 'bash':
        text = 'set -e\nsource ' + shlex.quote(str(script)) + '\ncomplete -p runx\n'
        queries = cases
        for i, (name, tokens, expected) in enumerate(queries):
            words = ['runx', *tokens]
            text += 'COMP_WORDS=(' + ' '.join(shlex.quote(x) for x in words) + '); COMP_CWORD=' + str(len(words)-1)
            text += '; COMPREPLY=(STALE); _runx_complete || :; printf "CASE ' + str(i) + '\\n"; printf "ITEM:%s\\n" "${COMPREPLY[@]}"; printf "END\\n"\n'
        driver = root / 'bash-driver.sh'
        driver.write_text(text, encoding='utf-8', newline='\n')
        out = invoke([path, '--noprofile', '--norc', str(driver)])
        (root / 'bash-output.txt').write_text(out, encoding='utf-8')
        sections = out.split('CASE ')[1:]
        assert len(sections) == len(queries), out
        record(shell, '原生注册', [out.splitlines()[0]], ['complete -F _runx_complete runx'])
        for (name, tokens, expected), section in zip(queries, sections):
            record(shell, name, [x[5:] for x in section.splitlines() if x.startswith('ITEM:') and x != 'ITEM:'], expected)
    elif shell == 'pwsh':
        quote = lambda s: "'" + s.replace("'", "''") + "'"
        queries = [dict(name=name, text='runx ' + ' '.join(tokens)) for name, tokens, expected in cases]
        queries.append(dict(name='目录路径保持原子', text='runx output __runx_repo_'))
        data = root / 'queries.json'
        data.write_text(json.dumps(queries, ensure_ascii=False), encoding='utf-8')
        driver = root / 'pwsh-driver.ps1'
        # 同时检查注册回调和真实 TabExpansion2，区分注册器候选与 Shell 自动文件补全。
        probe = r"""
function Register-ArgumentCompleter {
    param([switch]$Native,[string[]]$CommandName,[scriptblock]$ScriptBlock)
    $script:runxCompleter = $ScriptBlock
    Microsoft.PowerShell.Core\Register-ArgumentCompleter @PSBoundParameters
}
function Get-DirectCount([string]$text) {
    $tree = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$null, [ref]$null)
    $command = $tree.EndBlock.Statements[0].PipelineElements[0]
    $prefix = $command.CommandElements[-1].Extent.Text
    return @(& $script:runxCompleter $prefix $command $text.Length).Count
}
"""
        driver.write_text("$ErrorActionPreference='Stop'\n[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)\n" + probe + ". " + quote(str(script)) + '\n$Error.Clear();$rows=@();foreach($q in (Get-Content -LiteralPath '
            + quote(str(data)) + ' -Raw|ConvertFrom-Json)){$c=TabExpansion2 $q.text $q.text.Length;$rows+=@{name=$q.name;direct=(Get-DirectCount $q.text);values=@($c.CompletionMatches|ForEach-Object CompletionText)}};'
            + "if($Error.Count){throw ($Error|Out-String)};ConvertTo-Json -InputObject $rows -Depth 5", encoding='utf-8')
        out = invoke([path, '-NoProfile', '-NonInteractive', '-File', str(driver)])
        (root / 'pwsh-output.json').write_text(out, encoding='utf-8')
        values = json.loads(out)
        assert len(values) == len(queries)
        for (name, tokens, expected), result in zip(cases, values):
            # 引号是PowerShell原生参数引用；安全解析字面量，不执行候选。
            actual = [x[1:-1].replace("''", "'") if x.startswith("'") and x.endswith("'") else x for x in result['values']]
            if name in ('目录原子路径', '比较第二个目录', '诊断文件路径'):
                assert result['direct'] == 1, result
                actual = [value[2:] if value.startswith(('./', '.\\')) else value for value in actual]
                actual = [value.rstrip('/\\') for value in actual]
            if name in ('已有目录不再建议', '比较两个目录已齐'):
                assert result['direct'] == 0, result
                # 注册器已返回零项；PowerShell会回退自己的文件系统候选。
                rows.append(dict(shell=shell,name=name,actual=actual,shell_fallback=True,
                    passed=not actual or len(actual)==1 and actual[0].lstrip('./\\').rstrip('/\\')=='__runx_repo_中文 空格'))
            else: record(shell, name, actual, expected)
        file_values = values[-1]['values']
        rows.append(dict(shell=shell, name='文件路径保持原子', actual=file_values,
                         passed=len(file_values) == 1 and file_values[0].startswith("'") and file_values[0].endswith("'") and '__runx_repo_中文 空格' in file_values[0]))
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
            setup += r''';zstyle ':completion:*:parameters' extra-verbose yes;bindkey -e;KEYTIMEOUT=1;function _runx_capture(){zle -I;local -a parsed;parsed=( ${(z)BUFFER} );parsed=("${(@Q)parsed}");print -r -- "BUFFER:$BUFFER";print -r -- "WORDS:${(j:|:)parsed}";};zle -N _runx_capture;bindkey '^X' _runx_capture;print 'RUNX_READY' ''' + '\n'
            os.write(fd, setup.encode())
            assert '\r\nRUNX_READY\r\n' in read(2)
            for name, tokens, expected in cases:
                query = 'runx ' + ' '.join(tokens)
                os.write(fd, (query + '\t').encode())
                read()
                os.write(fd, b'\x18')
                observed = read()
                target = query if not expected else ' '.join(query.split(' ')[:-1] + expected)
                if name in ('目录原子路径', '比较第二个目录', '诊断文件路径'): target = None
                buffers = re.findall(r'BUFFER:([^\r\n]*)', observed)
                rows.append(dict(shell=shell, name=name, query=query, expected=target, observed=observed,
                                 passed=(any(value.rstrip() == target.rstrip() for value in buffers) if target is not None else any(value.rstrip('/') == '|'.join(['runx', *tokens[:-1], *expected]) for value in re.findall(r'WORDS:([^\r\n]*)', observed)))))
                os.write(fd, b'\x03')
                read(.1)
            query = 'runx output __runx_repo_'
            os.write(fd, (query + '\t').encode())
            read()
            os.write(fd, b'\x18')
            observed = read()
            parsed = re.findall(r'WORDS:([^\r\n]*)', observed)
            rows.append(dict(shell=shell, name='文件路径保持原子', observed=observed,
                             passed=any(value.rstrip('/') == '|'.join(['runx', 'output', '__runx_repo_中文 空格']) for value in parsed)))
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
