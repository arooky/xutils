"""检查命令行子串只命中真实目标，不把查询器的参数当作搜索结果。"""
import json
import subprocess
import sys
import uuid


def query(exe, *names, show=False):
    flags = ["--show-command-line"] if show else []
    p = subprocess.run([exe, "--json", "--command-line", *flags, *names], capture_output=True, timeout=12)
    if not show and any(name.encode() in p.stdout + p.stderr for name in names):
        raise AssertionError("命令行匹配回显了查询词")
    body = json.loads(p.stdout)
    if p.returncode == 1 and body["error"]["code"] == "no_match" and body["result"] is None:
        return []
    if p.returncode != 0 or not body["ok"]:
        raise AssertionError((p.returncode, p.stderr, body.get("error")))
    rows = body["result"]["processes"]
    if not show and (body["result"]["queries"] is not None or any("command_line" in row for row in rows)):
        raise AssertionError("仅搜索时泄露命令行")
    return rows


def main(exe):
    token = "pidofx-" + uuid.uuid4().hex
    before = query(exe, token)
    # 启动后再生成的标记只传给此子进程和查询器。用 stdin 管道控制目标寿命。
    with subprocess.Popen([sys.executable, "-c", "import sys; sys.stdin.read()", token],
                          stdin=subprocess.PIPE) as target:
        during = query(exe, token)
        explicit = query(exe, token, show=True)
        if len(explicit) != 1 or explicit[0]["pid"] != target.pid or token not in explicit[0]["command_line"]:
            raise AssertionError("显式回显应包含受控进程的命令行")
    after = query(exe, token)
    pids = [[p["pid"] for p in rows] for rows in (before, during, after)]
    if pids != [[], [target.pid], []]:
        raise AssertionError(f"目标 PID {target.pid}，启动前、运行中、退出后的命中分别为 {pids}")


if __name__ == "__main__":
    main(sys.argv[1])
