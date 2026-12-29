"""固定事件顺序，验证整批溢出、末条路径和子进程看到的警告顺序。"""
import json
from pathlib import Path
import subprocess
import sys
import tempfile


driver = Path(sys.argv[1]).resolve()
warning = "watchfile: 监视事件可能遗漏，请重新扫描目录"
child = [sys.executable, "-B", "-c", "import sys; print('child', file=sys.stderr)"]


def run(name, *flags, debounce="1ms", expected=0):
    proc = subprocess.run([driver, name, "--ext", "txt", "--debounce", debounce,
                           *flags, "--then", "--", *child], cwd=root, capture_output=True,
                          encoding="utf-8", timeout=8)
    assert proc.returncode == expected, (name, proc)
    return proc.stdout.splitlines(), proc.stderr.splitlines()


with tempfile.TemporaryDirectory(prefix="watchfile-overflow-") as root:
    for name, count, path in [("first", 2, "b.txt"), ("normal", 2, "b.txt"),
                              ("middle", 3, "b.txt"), ("last", 2, "last"), ("twice", 3, "b.txt")]:
        (Path(root) / name).mkdir()
        output, errors = run(name, "--once", "--json")
        assert len(output) == 1, (name, output)
        result = json.loads(output[0])["result"]
        assert (result["kind"], result["count"], result["path"]) == ("mixed", count, path), result
        assert result.get("overflowed") is (name != "normal"), (name, result)
        assert result["then_exit_code"] == 0
        assert errors == (["child"] if name == "normal" else [warning, "child"]), (name, errors)

    output, errors = run("first", "--once", "-q")
    assert output == ["b.txt"] and errors == [warning, "child"], (output, errors)
    output, errors = run("middle", "--once", "--no-color")
    assert len(output) == 1 and "mixed  b.txt" in output[0] and errors == [warning, "child"], (output, errors)

    output, errors = run("first", "--json", debounce="0")
    batches = [json.loads(line)["result"] for line in output]
    assert [(b["kind"], b["overflowed"], b["count"]) for b in batches] == [
        ("overflow", True, 1), ("modified", False, 1)], batches
    assert errors == [warning, "child", "child"], errors

    for name in ("bad-last", "bad-old"):
        (Path(root) / name).mkdir()
        output, errors = run(name, "--once", "--json", expected=3)
        assert len(output) == 1 and errors == ([warning] if name == "bad-last" else []), (output, errors)
        body = json.loads(output[0])
        assert body["ok"] is False and body["result"] is None and body["error"]["code"] == "invalid_input", body

    (Path(root) / "filtered").mkdir()
    output, errors = run("filtered", "--once", "--json", "--exclude", "a*")
    result = json.loads(output[0])["result"]
    assert result["path"] == "b.txt" and result["count"] == 1 and errors == ["child"], (result, errors)
