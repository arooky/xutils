"""用独立 Windows 控制台或 Unix 伪终端验收 logx，同时对照管道。"""
import errno
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

EXE = Path(sys.argv[1]).resolve()
WIN = os.name == "nt"
if not WIN:
    import pty
    import tty


def windows_console(terminal, args):
    # 子进程独占隐藏控制台，只读取本夹具的屏幕缓冲，不接触用户的终端。
    import ctypes
    import msvcrt
    import io
    with io.FileIO(os.open("CONOUT$", os.O_RDWR | os.O_BINARY), "r+b") as screen:
        streams = dict(stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        streams[terminal] = screen
        child = subprocess.run([str(EXE), *args], **streams, stdin=subprocess.DEVNULL, timeout=7)
        Path("pipe").write_bytes(child.stderr if terminal == "stdout" else child.stdout)
        size = os.get_terminal_size(screen.fileno())
        buf = ctypes.create_unicode_buffer(size.columns * 10)
        n = ctypes.c_uint()
        handle = ctypes.c_void_p(msvcrt.get_osfhandle(screen.fileno()))
        if not ctypes.windll.kernel32.ReadConsoleOutputCharacterW(handle, buf, len(buf), 0, ctypes.byref(n)):
            raise ctypes.WinError()
        Path("screen").write_bytes(buf[:n.value].encode())
        sys.exit(child.returncode)


if WIN and sys.argv[2:3] == ["--console"]:
    windows_console(sys.argv[3], sys.argv[4:])


def execute(*args, terminal=None, code=0, no_color=False):
    env = os.environ.copy()
    env.pop("NO_COLOR", None)
    if no_color:
        env["NO_COLOR"] = "1"
    cmd = [str(EXE), *args]
    streams = dict(stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if terminal and WIN:
        startup = subprocess.STARTUPINFO()
        startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        startup.wShowWindow = subprocess.SW_HIDE
        p = subprocess.run([sys.executable, "-B", str(Path(__file__).resolve()), str(EXE), "--console", terminal, *args],
                           cwd=root, env=env, capture_output=True, timeout=12,
                           creationflags=subprocess.CREATE_NEW_CONSOLE, startupinfo=startup)
        assert p.returncode == code, (args, p.returncode, p.stderr)
        screen = (root / "screen").read_bytes()
        pipe = (root / "pipe").read_bytes()
        return (screen, pipe) if terminal == "stdout" else (pipe, screen)
    if terminal and not WIN:
        master, slave = pty.openpty()
        tty.setraw(slave)
        streams[terminal] = slave
    try:
        p = subprocess.run(cmd, cwd=root, env=env, stdin=subprocess.DEVNULL, **streams, timeout=10)
        assert p.returncode == code, (args, p.returncode, p.stderr)
        if not terminal:
            return p.stdout, p.stderr
        # 本夹具的每次输出均小于终端缓冲区。
        os.close(slave)
        slave = None
        data = bytearray()
        while True:
            try:
                part = os.read(master, 4096)
            except OSError as exc:
                if exc.errno != errno.EIO:
                    raise
                break
            if not part:
                break
            data.extend(part)
        return (bytes(data), p.stderr) if terminal == "stdout" else (p.stdout, bytes(data))
    finally:
        if terminal and not WIN:
            if slave is not None:
                os.close(slave)
            os.close(master)


with tempfile.TemporaryDirectory(prefix="logx-tty-") as tmp:
    root = Path(tmp)
    msg = "中文A\x1b[31mBC\tD\x1b[0m"
    line = msg.encode()
    (root / "one.log").write_bytes(line + b"\nhit\n" + line + b"\n")
    (root / "cr.log").write_bytes(b"before\rafter\n")
    assert execute("-q", "cr.log")[0] == b"before\nafter\n"
    pipe, _ = execute("-q", "one.log")
    assert pipe == line + b"\nhit\n" + line + b"\n", repr(pipe)
    raw = json.loads(execute("--json", "one.log")[0])
    assert raw["result"]["events"][0]["message"] == msg
    escaped = r"A\x1b[31mBC\tD\x1b[0m".encode()
    for opts in [("-q",), ("--no-color", "-C", "1", "--contains", "hit")]:
        text, _ = execute(*opts, "one.log", terminal="stdout")
        print("tty", opts, repr(text[:120]), flush=True)
        assert text.count(escaped) == 2 and b"\x1b" not in text and "中文".encode() in text
    # Windows 文件名不能含 ESC 或制表符，改用合法来源并在过滤条件中放入 ESC。
    odd = "follow.log" if WIN else "part\x1b[2J\t.log"
    (root / odd).write_bytes(line + b"\n")
    if WIN:
        out, err = execute("-vv", "--contains", "A\x1b", odd, terminal="stderr", no_color=True)
        assert line in out and b"\\x1b" in err and b"\x1b" not in err, (out, err)
    else:
        text, _ = execute("one.log", odd, terminal="stdout")
        assert b"part\\x1b[2J\\t.log" in text and b"\x1b" not in text
        for no_color in (True, False):
            out, err = execute("-vv", "--contains", "A\x1b", odd, terminal="stderr", no_color=no_color)
            assert line in out and b"\\x1b" in err and b"\x1b[2J" not in err
            assert (b"\x1b[33m" in err) == (not no_color)
        _, err = execute(odd + ".absent", terminal="stderr", code=4)
        assert b"\x1b" not in err and b"\\x1b" in err
    followed, _ = execute("-f", "--idle-timeout", "250ms", odd, terminal="stdout")
    assert escaped in followed and b"\x1b" not in followed
    # Windows 屏幕缓冲只有网格，不能还原 JSONL 的换行边界。
    stream, _ = execute("-f", "--idle-timeout", "250ms", "--json", odd, terminal=None if WIN else "stdout")
    events = [json.loads(row)["result"]["events"][0] for row in stream.splitlines()]
    assert len(events) == 1 and events[0]["message"] == msg and events[0]["path"] == odd
    print("终端字段、管道原始字节和结构化输出通过")
