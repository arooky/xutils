"""在独立 Zsh 行编辑器中触发 Tab，读取编辑缓冲区，不提交命令。"""
import os
from pathlib import Path
import pty
import select
import shlex
import signal
import sys
import time


def wait_for(fd, marker):
    deadline = time.monotonic() + 5
    data = bytearray()
    while marker not in data:
        left = deadline - time.monotonic()
        if left <= 0 or not select.select([fd], [], [], left)[0]:
            raise TimeoutError("Zsh 未就绪或未返回编辑结果")
        data.extend(os.read(fd, 8192))


def main(executable, prefix):
    root = Path.cwd()
    setup = []
    if prefix:
        modules = sorted((Path(prefix) / "usr/lib").glob("*/zsh/*"))
        functions = sorted(p for p in (Path(prefix) / "usr/share/zsh/functions").rglob("*") if p.is_dir())
        if not modules or not functions:
            raise RuntimeError("私有 Zsh 模块或函数缺失")
        setup += ["module_path=(" + shlex.join(map(str, modules)) + " $module_path)",
                  "fpath=(" + shlex.join(map(str, functions)) + " $fpath)"]
    setup += [
        "autoload -Uz compinit", "compinit -D -i", "source ./completion.ps1",
        "PROMPT='URLX_READY> '", "RPROMPT=''", "unsetopt BEEP",
        "save_buffer() { print -rn -- \"$BUFFER\" > result; BUFFER=''; print -r -- URLX_DONE; zle reset-prompt; }",
        "zle -N save_buffer", "bindkey '^X' save_buffer",
    ]
    (root / ".zshrc").write_text("\n".join(setup) + "\n", encoding="utf-8")
    pid, master = pty.fork()
    if pid == 0:
        os.execve(executable, [executable, "-d", "-i"], dict(os.environ, ZDOTDIR=str(root), TERM="xterm"))
    try:
        wait_for(master, b"URLX_READY> ")
        for index, (query, suffix) in enumerate([
            ("en", "code"), ("--json jo", "in"), ("--co", "mpletion"),
            ("--completion z", "sh"), ("--completion=p", "wsh"),
            ("--normalize=f", "alse"), ("join --norm", "alize"),
            ("set --norm", "alize"), ("encode --norm", ""), ("decode --se", ""),
            ("set --se", ""), ("--set --se", ""), ("--set q=x --se", "t"),
            ("--set q=x en", ""), ("-- --se", ""), ("--json --co", ""),
            ("'https://u:SYNTHETIC@h/' --se", "t"), ("'$(touch unexpected)'", ""),
        ], 1):
            line = "urlx " + query
            os.write(master, line.encode() + b"\t\x18")
            wait_for(master, b"URLX_DONE")
            if (root / "result").read_text(encoding="utf-8").rstrip() != line + suffix:
                raise AssertionError(f"Zsh 第 {index} 项编辑结果不符")
    finally:
        os.kill(pid, signal.SIGKILL)
        os.waitpid(pid, 0)
        os.close(master)


if __name__ == "__main__":
    main(*sys.argv[1:])
