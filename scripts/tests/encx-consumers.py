#!/usr/bin/env python3
"""Linux 真实 Bash/Zsh 行编辑与 man/groff 消费，可输入 Windows 产物发出的原始工件。"""
import argparse
import base64
import errno
import json
import os
from pathlib import Path
import pty
import re
import select
import shlex
import signal
import subprocess
import tempfile
import time

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--artifacts", type=Path, required=True)
parser.add_argument("--logs", type=Path, required=True)
parser.add_argument("--zsh-root", type=Path, required=True)
args = parser.parse_args()
artifacts, logs, tools = args.artifacts.resolve(), args.logs.resolve(), args.zsh_root.resolve()
logs.mkdir(exist_ok=False, parents=True)
results = []
meta = json.loads((artifacts/"metadata.json").read_text(encoding="utf-8"))


def check(value, message):
    if not value:
        raise AssertionError(message)


def command(name, argv, **kwargs):
    p = subprocess.run(argv, capture_output=True, timeout=30, **kwargs)
    results.append(dict(name=name, command=argv, exit_code=p.returncode,
                        stdout_base64=base64.b64encode(p.stdout).decode(),
                        stderr_base64=base64.b64encode(p.stderr).decode()))
    check(p.returncode == 0, name + ": " + repr(p.stderr))
    return p


def readline(shell, script, root):
    if shell == "zsh":
        functions = [p for p in (tools/"usr/share/zsh/functions").rglob("*") if p.is_dir()]
        modules = [p for p in (tools/"usr/lib/x86_64-linux-gnu/zsh").glob("*") if p.is_dir()]
        startup = "module_path=(" + " ".join(shlex.quote(str(p)) for p in modules) + ")\n"
        startup += "fpath=(" + " ".join(shlex.quote(str(p)) for p in functions) + ")\n"
        (root/".zshenv").write_text(startup, encoding="utf-8")
        (root/".zshrc").write_text("", encoding="utf-8")
    pid, fd = pty.fork()
    if pid == 0:
        os.chdir(root)
        env = os.environ.copy()
        env.update(TERM="xterm", LC_ALL="C.UTF-8", ZDOTDIR=str(root))
        binary = "/bin/bash" if shell == "bash" else str(tools/"usr/bin/zsh")
        os.execve(binary, [binary, "--noprofile", "--norc", "-i"] if shell == "bash" else [binary, "-d", "-i"], env)
    transcript = bytearray()

    def until(pattern, timeout=20):
        captured = bytearray()
        stop = time.monotonic()+timeout
        while time.monotonic() < stop:
            if select.select([fd], [], [], 0.2)[0]:
                try:
                    chunk = os.read(fd, 65536)
                except OSError as error:
                    if error.errno == errno.EIO:
                        break
                    raise
                if not chunk:
                    break
                captured.extend(chunk); transcript.extend(chunk)
                match = re.search(pattern, captured, re.S)
                if match:
                    return match
        raise AssertionError(f"{shell} 消费超时或退出: {captured!r}")

    try:
        quoted = shlex.quote(str(script))
        if shell == "bash":
            setup = ("source "+quoted+"; PS1='__READY__'; "
                     'capture(){ printf "\\n__CAPTURE__%s__END__\\n" "$READLINE_LINE"; READLINE_LINE=; READLINE_POINT=0; }; '
                     """bind -x '"\\C-x":capture'""")
        else:
            functions = sorted(p for p in (tools/"usr/share/zsh/functions").rglob("*") if p.is_dir())
            modules = sorted((tools/"usr/lib/x86_64-linux-gnu/zsh").glob("*"))
            setup = ("module_path=("+ " ".join(shlex.quote(str(p)) for p in modules) +" $module_path); "
                     "fpath=("+ " ".join(shlex.quote(str(p)) for p in functions) +" $fpath); "
                     "autoload -Uz compinit; compinit -i -D; source "+quoted+"; PROMPT='__READY__'; "
                     'capture(){ print -r -- "__CAP""TURE__${BUFFER}__END__"; BUFFER=""; zle accept-line; }; '
                     "zle -N capture; bindkey '^X' capture")
        setup += "; printf '\\n__SETUP_DONE__\\n'"
        os.write(fd, setup.encode()+b"\n")
        until(rb"\r?\n__SETUP_DONE__\r?\n")
        cases = [("encx convert --from cp9", "cp932"),
                 ("encx convert --to ms9", "ms932"),
                 ("encx convert --to windows-1", "windows-1252"),
                 ("encx convert --to cp12", "cp1252"),
                 ("encx newline --from windows-1", "windows-1"),
                 ("encx find --not cp9", "cp9"),
                 ("encx inspect --expect-encoding cp9", "cp9"),
                 ("encx inspect safe", "safe 空'引号;$x`&().txt")]
        for line, expected in cases:
            os.write(fd, line.encode()+b"\t")
            time.sleep(0.2)
            os.write(fd, b"\x18")
            match = until(rb"__CAPTURE__(.*?)__END__")
            actual = match.group(1).decode().replace("\r", "")
            parsed = shlex.split(actual)
            check(parsed[-1] == expected, f"{shell}: {line!r} → {actual!r}, 预期 {expected!r}")
            results.append(dict(name=shell+"真实行编辑补全", input=line, buffer=actual, parsed=parsed, status="passed"))
        check(b"no matches found:" not in transcript, shell+" 补全出现诊断")
        (logs/(shell+".terminal")).write_bytes(transcript)
    finally:
        (logs/(shell+".terminal")).write_bytes(transcript)
        os.write(fd, b"\x03exit\n")
        deadline = time.monotonic()+3
        while time.monotonic() < deadline:
            found, _ = os.waitpid(pid, os.WNOHANG)
            if found:
                break
            time.sleep(0.1)
        else:
            os.kill(pid, signal.SIGKILL)
            os.waitpid(pid, 0)
        os.close(fd)


try:
    command("bash语法", ["/bin/bash", "-n", str(artifacts/"completion.bash")])
    command("zsh语法", [str(tools/"usr/bin/zsh"), "-n", str(artifacts/"completion.zsh")])
    with tempfile.TemporaryDirectory(prefix="encx-readline-") as temp:
        root = Path(temp)
        (root/"safe 空'引号;$x`&().txt").write_text("synthetic", encoding="utf-8")
        for shell in ("bash", "zsh"):
            readline(shell, artifacts/("completion."+shell), root)
    env = os.environ.copy(); env.update(MANPAGER="cat", PAGER="cat", MANWIDTH="120", LC_ALL="C.UTF-8")
    for name, argv in (("groff实际渲染", ["groff", "-Tutf8", "-man", str(artifacts/"encx.1")]),
                       ("man实际消费", ["man", "-l", str(artifacts/"encx.1")])):
        p = command(name, argv, env=env)
        text = re.sub(rb".\x08", b"", p.stdout).decode("utf-8", "replace")
        check(all(word in text for word in ("encx", "convert", "cp932", "windows-1252")), name+" 内容缺失")
    status, error_text = "passed", None
    print("Bash/Zsh 真实行编辑与 man/groff 消费通过")
except Exception as error:
    status, error_text = "failed", str(error)
finally:
    (logs/"result.json").write_text(json.dumps(dict(status=status, source=meta, error=error_text, checks=results), ensure_ascii=False, indent=2), encoding="utf-8")
if status != "passed":
    raise SystemExit(error_text)
