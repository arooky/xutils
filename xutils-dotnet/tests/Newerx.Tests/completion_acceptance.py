"""实际加载并消费Newerx补全；私有环境、合成变量/文件，不执行任何候选。"""
import argparse
import base64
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
p.add_argument('--locale',default='C')
a = p.parse_args()
exe = a.executable.resolve()
root = a.fixtures.resolve()
root.mkdir(parents=True, exist_ok=False)
filename = '__newerx_file_中文😀 空格;文件.txt'
(root / filename).write_text('只作路径候选，不读取或执行', encoding='utf-8')
(root / '.git').mkdir()
(root / 'subdir').mkdir()
(root / '__newerx_repo_中文 空格').mkdir()
for name in ['completion', 'man']:
    (root / name).write_text('普通位置文件',encoding='utf-8')
(root / '--man').write_text('字面pathspec候选', encoding='utf-8')
env = {'PATH': str(exe.parent) + os.pathsep + ('/usr/bin:/bin' if os.name != 'nt' else ''),
       'HOME': str(root), 'USERPROFILE': str(root), 'TEMP': str(root), 'TMP': str(root),
       'NEWERX_COMPLETION_SYNTHETIC': '不得输出的合成值', 'NO_COLOR': '1','LC_ALL':a.locale}
if os.name == 'nt': env.update({key:os.environ[key] for key in ['SystemRoot','PATHEXT','WINDIR'] if key in os.environ})
rows = []
history = []
def incomplete(kind, error, trace):
    a.report.write_text(json.dumps(dict(executable=str(exe), completed=False, records=rows, transcript=history,
        unexpected_failure=dict(type=kind.__name__, reason=str(error))), ensure_ascii=False, indent=2), encoding='utf-8')
    sys.__excepthook__(kind, error, trace)
sys.excepthook = incomplete

cases = [
 ('平坦shell枚举',['--completion','zs'],['zsh']),
 ('等号shell枚举',['--completion=zs'],['--completion=zsh']),
 ('输入后不建议文档值',['before.txt','--completion=zs'],[]),
 ('比较选项后不建议文档值',['--recursive','--completion','zs'],[]),
 ('不存在目录不报错',['missing-directory/__'],[]),
 ('容差候选',['--tolerance','1'],['1s','1m30s']),
 ('等号容差候选',['--tolerance=5'],['--tolerance=500ms']),
 ('容差值不占位置',['--tolerance','1s','before.txt','__newerx_file_'],[filename]),
 ('两输入后仍可修饰',['before.txt','after.txt','--recur'],['--recursive']),
 ('两输入后不再补文件',['before.txt','after.txt','__newerx_file_'],[]),
 ('减号是普通位置',['-','before.txt','__newerx_file_'],[]),
 ('JSON排除文档',['--json','--ma'],[]),
 ('递归排除文档',['--recursive','--comp'],[]),
 ('输入路径排除文档',['before.txt','--comp'],[]),
 ('平坦man保留帮助',['--man','--h'],['--help']),
 ('补全不建议比较',['--completion','bash','--recur'],[]),
 ('completion是普通路径',['compl'],['completion']),
 ('man是普通路径',['ma'],['man']),
 ('减号路径消歧',['--','--ma'],['./--man']),
 ('两个位置均可补文件',['before.txt','__newerx_file_'],[filename]),
 ('独立布尔值不占位置',['--json','false','before.txt','__newerx_file_'],[filename]),
 ('quiet布尔值不占位置',['--quiet','false','before.txt','__newerx_file_'],[filename]),
 ('no-color布尔值不占位置',['--no-color','false','before.txt','__newerx_file_'],[filename]),
 ('文件路径保持原子',['__newerx_file_'],[filename]),
 ('--后文件路径保持原子',['--','__newerx_file_'],[filename]),
 ('递归只补目录',['--recursive','__newerx_file_'],[]),
 ('递归目录候选',['--recursive','__newerx_repo_'],['__newerx_repo_中文 空格']),
 ('递归false可补文件',['--recursive','false','before.txt','__newerx_file_'],[filename]),
 ('递归等号false可补文件',['--recursive=false','before.txt','__newerx_file_'],[filename]),
]

for prefix,suffix in [('quote',"quo'te"),('smart','‘a’'),('dollar','$value'),('tick','`x`'),('paren','(x)')]:
    name='__newerx_'+prefix+'_'+suffix+'.txt';(root/name).write_text('安全引用夹具',encoding='utf-8')
    cases.append(('安全引用-'+prefix,['--','__newerx_'+prefix+'_'],[name]))

if os.name=='posix':
 for prefix,suffix in [('newline','line\nbreak'),('pipe','a|b')]:
  name='__newerx_'+prefix+'_'+suffix+'.txt';(root/name).write_text('合法POSIX路径',encoding='utf-8');cases.append(('安全引用-'+prefix,['--','__newerx_'+prefix+'_'],[name]))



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
    script = root / ('newerx-completion.' + ('ps1' if shell == 'pwsh' else shell))
    script.write_text(invoke([str(exe), '--completion', shell]), encoding='utf-8', newline='\n')
    if shell == 'bash':
        text = 'set -e\nsource ' + shlex.quote(str(script)) + '\ncomplete -p newerx\n'
        queries = cases + [('文件路径保持原子', ['--', '__newerx_file_'], [filename]),
                           ('Readline等号布尔值不占位置', ['--json', '=', 'false', 'before.txt', '__newerx_file_'], [filename]),
                           ('Readline等号容差不占位置', ['--tolerance', '=', '1s', 'before.txt', '__newerx_file_'], [filename]),
                           ('Readline等号shell', ['--completion', '=', 'zs'], ['zsh'])]
        for i, (name, tokens, expected) in enumerate(queries):
            words = ['newerx', *tokens]
            text += 'COMP_WORDS=(' + ' '.join(shlex.quote(x) for x in words) + '); COMP_CWORD=' + str(len(words)-1)
            text += '; COMPREPLY=(STALE); _newerx_complete || :; printf "CASE ' + str(i) + '\\n"; for item in "${COMPREPLY[@]}";do printf "ITEM:";printf "%s" "$item"|base64|tr -d "\\n\\r";printf "\\n";done; printf "END\\n"\n'
        driver = root / 'bash-driver.sh'
        driver.write_text(text, encoding='utf-8', newline='\n')
        out = invoke([path, '--noprofile', '--norc', str(driver)])
        (root / 'bash-output.txt').write_text(out, encoding='utf-8')
        sections = out.split('CASE ')[1:]
        assert len(sections) == len(queries), out
        record(shell, '原生注册', [out.splitlines()[0]], ['complete -F _newerx_complete newerx'])
        for (name, tokens, expected), section in zip(queries, sections):
            record(shell, name, [shlex.split(base64.b64decode(x[5:]).decode('utf-8','strict'))[0] for x in section.splitlines() if x.startswith('ITEM:') and x != 'ITEM:'], expected)
    elif shell == 'pwsh':
        quote = lambda s: "'" + s.replace("'", "''") + "'"
        queries = [dict(name=name, text='newerx ' + ' '.join(tokens),word=tokens[-1]) for name, tokens, expected in cases]
        queries.append(dict(name='文件路径保持原子', text='newerx -- __newerx_file_',word='__newerx_file_'))
        data = root / 'queries.json'
        data.write_text(json.dumps(queries, ensure_ascii=False), encoding='utf-8')
        driver = root / 'pwsh-driver.ps1'
        driver.write_text("""$ErrorActionPreference='Stop'
$script:RealRegistration=Get-Command Register-ArgumentCompleter -CommandType Cmdlet
function Register-ArgumentCompleter {
 param([switch]$Native,[string[]]$CommandName,[scriptblock]$ScriptBlock)
 $script:ObservedCallback=$ScriptBlock
 & $script:RealRegistration @PSBoundParameters
}
. __SCRIPT__
Remove-Item Function:Register-ArgumentCompleter
$Error.Clear(); $rows=@()
foreach($q in (Get-Content -LiteralPath __DATA__ -Raw|ConvertFrom-Json)) {
 $c=TabExpansion2 $q.text $q.text.Length
 $raw=@($c.CompletionMatches|ForEach-Object CompletionText)
 $decoded=@(foreach($item in $raw) {
  $t=$null; $e=$null
  $ast=[System.Management.Automation.Language.Parser]::ParseInput(('newerx '+$item),[ref]$t,[ref]$e)
  if($e.Count){throw '候选不是有效PowerShell参数'}
  $part=$ast.EndBlock.Statements[0].PipelineElements[0].CommandElements[1]
  if($part -is [System.Management.Automation.Language.StringConstantExpressionAst]){$part.Value}else{$item}
 })
 $t=$null;$e=$null
 $queryAst=[System.Management.Automation.Language.Parser]::ParseInput($q.text,[ref]$t,[ref]$e)
 $directRaw=@(& $script:ObservedCallback $q.word $queryAst.EndBlock.Statements[0].PipelineElements[0] $q.text.Length|ForEach-Object CompletionText)
 $directValues=@(foreach($item in $directRaw){
  $t=$null;$e=$null;$ast=[System.Management.Automation.Language.Parser]::ParseInput(('newerx '+$item),[ref]$t,[ref]$e)
  if($e.Count){throw 'callback候选不是有效参数'}
  $part=$ast.EndBlock.Statements[0].PipelineElements[0].CommandElements[1]
  if($part -is [System.Management.Automation.Language.StringConstantExpressionAst]){$part.Value}else{$item}
 })
 $rows+=@{name=$q.name;raw_values=$raw;values=$decoded;callback_values=$directValues;callback_raw_values=$directRaw}
}
if($Error.Count){throw ($Error|Out-String)}
ConvertTo-Json -InputObject $rows -Depth 5
""".replace('__SCRIPT__',quote(str(script))).replace('__DATA__',quote(str(data))),encoding='utf-8')
        out = invoke([path, '-NoProfile', '-NonInteractive', '-File', str(driver)])
        (root / 'pwsh-output.json').write_text(out, encoding='utf-8')
        values = json.loads(out)
        assert len(values) == len(queries)
        for (name, tokens, expected), result in zip(cases, values):
            # PowerShell公开Parser已解析实际参数值，覆盖ASCII及弯单引号；不执行候选。
            direct=[value.replace('\\','/') if value.startswith(('./','.\\')) else value for value in result['callback_values']]
            record(shell,name+'（实际注册callback）',direct,expected)
            actual = result['values']
            if name in ['completion是普通路径','man是普通路径']:
                actual = [value[2:] if value.startswith(('./', '.\\')) else value for value in actual]
                actual = [value.rstrip('/\\') for value in actual]
            actual = [value.replace('\\', '/') if value.startswith(('./', '.\\')) else value for value in actual]
            if name == 'JSON排除文档':
                rows.append(dict(shell=shell, name=name + '（宿主文件回退）', actual=actual,
                    shell_fallback=True, passed=not actual or len(actual) == 1 and actual[0] in ['./--man', '.\\--man']))
            elif name in ['两输入后不再补文件','减号是普通位置','递归只补目录']:
                # 原生API零候选时宿主可回退文件；这不属于生成脚本的目录建议。
                rows.append(dict(shell=shell, name=name + '（宿主文件回退）', actual=actual,
                    shell_fallback=True, passed=not actual or len(actual) == 1 and actual[0].endswith(filename)))
            else: record(shell, name, actual, expected)
        record(shell,'文件路径保持原子（实际注册callback）',values[-1]['callback_values'],[filename])
        file_values = values[-1]['raw_values']
        rows.append(dict(shell=shell, name='文件路径保持原子', actual=file_values,
                         passed=len(file_values) == 1 and file_values[0].startswith("'") and file_values[0].endswith("'") and filename in file_values[0]))
    else:
        import pty
        import select
        import signal
        import termios
        home = root / 'zsh-home'
        home.mkdir()
        zroot = Path(path).resolve().parents[2]
        modules = [x for x in (zroot / 'usr/lib').glob('*/zsh/*') if x.is_dir()]
        (home / '.zshenv').write_text('module_path=(' + ' '.join(shlex.quote(str(x)) for x in modules) + ' $module_path)\n', encoding='utf-8')
        (home / '.zshrc').write_text("PROMPT='READY> '\n", encoding='utf-8')
        pid, fd = pty.fork()
        if pid == 0:
            private_mode=termios.tcgetattr(0);private_mode[1]&=~termios.OPOST;termios.tcsetattr(0,termios.TCSANOW,private_mode)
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
            setup += r''';zstyle ':completion:*:parameters' extra-verbose yes;bindkey -e;KEYTIMEOUT=1;function _newerx_capture(){zle -I;local -a parsed;parsed=( ${(z)BUFFER} );parsed=("${(@Q)parsed}");print -r -- "BUFFER:$BUFFER";print -r -- "WORDS:${(j:|:)parsed}";printf '\0ARGS_BEGIN\0';printf '%s\0' "${parsed[@]}";printf 'ARGS_END\0';};zle -N _newerx_capture;bindkey '^X' _newerx_capture;print 'NEWERX_READY' ''' + '\n'
            os.write(fd, setup.encode())
            assert re.search(r'\r?\nNEWERX_READY\r?\n',read(2))
            for name, tokens, expected in cases:
                query = 'newerx ' + ' '.join(tokens)
                os.write(fd, (query + '\t').encode())
                menu=read()
                os.write(fd, b'\x18')
                observed = read()
                target = query if not expected else ' '.join(query.split(' ')[:-1] + expected)
                if name in ['completion是普通路径','man是普通路径']: target += '/'
                if expected: target = None
                buffers = re.findall(r'BUFFER:([^\r\n]*)', observed)
                if len(expected)>1:
                    passed=all(item in menu+observed for item in expected) and any(value.rstrip()==query.rstrip() for value in buffers)
                    rows.append(dict(shell=shell,name=name,query=query,expected_candidates=expected,menu=menu,observed=observed,passed=passed))
                    os.write(fd,b'\x03');read(.1);continue
                rows.append(dict(shell=shell, name=name, query=query, expected=target, observed=observed,
                                 passed=(any(value.rstrip() == target.rstrip() for value in buffers) if target is not None else any(block.split('\0')[:-1]==['newerx',*tokens[:-1],*expected] for block in re.findall('\0ARGS_BEGIN\0(.*?)ARGS_END\0',observed,re.S)))))
                os.write(fd, b'\x03')
                read(.1)
            query = 'newerx -- __newerx_file_'
            os.write(fd, (query + '\t').encode())
            read()
            os.write(fd, b'\x18')
            observed = read()
            parsed = re.findall(r'WORDS:([^\r\n]*)', observed)
            rows.append(dict(shell=shell, name='文件路径保持原子', observed=observed,
                             passed=any(value == '|'.join(['newerx', '--', filename]) for value in parsed)))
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
result = dict(executable=str(exe), sha256=initial_hash, locale=a.locale, completed=True, records=rows, transcript=history,
              passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows))
a.report.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False, indent=2))
raise SystemExit(1 if not rows or result['failed'] else 0)
