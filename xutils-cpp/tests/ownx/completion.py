"""用三种真实 Shell 检查静态候选、选项终止符和补全时的执行边界。仅用于 Linux 专项。"""

import argparse
import os
from pathlib import Path
import pty
import select
import shlex
import subprocess
import tempfile
import time


def check_zsh(args, root, env):
    setup = []
    if args.prefix:
        prefix = Path(args.prefix)
        modules = list((prefix / 'usr/lib').glob('*/zsh/*'))
        functions = [p for p in (prefix / 'usr/share/zsh/functions').rglob('*') if p.is_dir()]
        if not modules or not functions:
            raise RuntimeError('私有 Zsh 模块或补全函数缺失')
        setup += ['module_path=(' + shlex.join(map(str, modules)) + ' $module_path)',
                  'fpath=(' + shlex.join(map(str, functions)) + ' $fpath)']
    # 在行编辑器内截取补全后的缓冲区，不发送回车。
    setup += ['autoload -Uz compinit', 'compinit -D -i', 'source ./ownx.zsh',
              'PROMPT="OWNX_READY> "', 'RPROMPT=""', 'unsetopt BEEP',
              'record() { print -r -- "$BUFFER" >> result; BUFFER="" }',
              'zle -N record', "bindkey '^X' record"]
    (root / '.zshrc').write_text('\n'.join(setup) + '\n')
    master, slave = pty.openpty()
    process = subprocess.Popen([args.zsh, '-d', '-i'], cwd=root, env=env, stdin=slave,
                               stdout=slave, stderr=slave, start_new_session=True)
    os.close(slave)
    try:
        data = bytearray()
        deadline = time.monotonic() + 8
        while b'OWNX_READY> ' not in data:
            if not select.select([master], [], [], max(0, deadline - time.monotonic()))[0]:
                raise RuntimeError(data)
            data.extend(os.read(master, 65536))
        for line in ['ownx soc', 'ownx --diag', 'ownx --exp', 'ownx --completion z', 'ownx -- --diag']:
            os.write(master, line.encode() + b'\t\x18')
        os.write(master, b'\x04')
        if process.wait(timeout=5) != 0:
            raise RuntimeError('Zsh 补全会话异常退出')
        actual = [s.rstrip() for s in (root / 'result').read_text().splitlines()]
        if actual != ['ownx socket', 'ownx --diagnostics', 'ownx --explain', 'ownx --completion zsh', 'ownx -- --diag']:
            raise RuntimeError(actual)
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()
        os.close(master)


parser = argparse.ArgumentParser()
parser.add_argument('--exe', type=Path, required=True)
parser.add_argument('--bash', default='bash')
parser.add_argument('--zsh', default='zsh')
parser.add_argument('--prefix')
parser.add_argument('--pwsh', default='pwsh')
args = parser.parse_args()
with tempfile.TemporaryDirectory(prefix='ownx-completion-') as directory:
    root = Path(directory)
    env = dict(os.environ, HOME=directory, ZDOTDIR=directory, TERM='xterm',
               PATH=directory + ':' + os.environ['PATH'], POWERSHELL_TELEMETRY_OPTOUT='1')
    for shell in ['bash', 'zsh', 'pwsh']:
        result = subprocess.run([args.exe.resolve(), '--completion', shell],
                                capture_output=True, check=True, timeout=5)
        if result.stderr or not result.stdout:
            raise RuntimeError(shell)
        (root / ('ownx.' + ('ps1' if shell == 'pwsh' else shell))).write_bytes(result.stdout)
    sentinel = root / 'ownx'
    sentinel.write_text('#!/bin/sh\n: > "$HOME/invoked"\nexit 1\n')
    sentinel.chmod(0o700)
    subprocess.run([args.bash, '--noprofile', '--norc', '-c', r'''
set -eu
source ./ownx.bash
[[ "$(complete -p ownx)" == "complete -F _ownx ownx" ]]
check() {
    local expected=$1
    shift
    COMP_WORDS=(ownx "$@")
    COMP_CWORD=$#
    _ownx
    [[ "${COMPREPLY[*]}" == "$expected" ]]
}
check socket soc
check --diagnostics --diag
check --explain --exp
check zsh --completion z
check "" -- --diag
'''], check=True, timeout=8, env=env, cwd=root)
    print('Bash 补全函数通过')
    check_zsh(args, root, env)
    print('Zsh 交互式 TAB 通过')
    subprocess.run([args.pwsh, '-NoProfile', '-NonInteractive', '-Command', r'''
$ErrorActionPreference = 'Stop'
. ./ownx.ps1
function Test-OwnxCompletion($line, $expected) {
    $items = @( (TabExpansion2 $line $line.Length).CompletionMatches | ForEach-Object CompletionText )
    if ($items -cnotcontains $expected) { throw "$line -> $items" }
}
Test-OwnxCompletion 'ownx soc' socket
Test-OwnxCompletion 'ownx --diag' --diagnostics
Test-OwnxCompletion 'ownx --exp' --explain
Test-OwnxCompletion 'ownx --completion z' zsh
$line = 'ownx -- --diag'
if ((TabExpansion2 $line $line.Length).CompletionMatches.CompletionText -ccontains '--diagnostics') {
    throw '越过选项终止符'
}
'''], check=True, timeout=15, env=env, cwd=root)
    print('PowerShell TabExpansion2 通过')
    if (root / 'invoked').exists():
        raise RuntimeError('补全执行了目标程序')
    print('未调用目标程序')
