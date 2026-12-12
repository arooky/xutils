"""跳过审计的合成正负例。所有事件和索引只存在于测试私有目录。"""
from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch
import hashlib
import json
import runpy
import sys
import unittest


SCRIPT = Path(__file__).with_name("go-skip-audit.py")
AUDIT = runpy.run_path(str(SCRIPT))
PREFIX, HEAP = AUDIT["PREFIX"], AUDIT["HEAP"]
SHA = "a" * 40
PLATFORM = (PREFIX + "recentx/cli", "TestUnixParentAfterLink")
WAIT = (PREFIX + "waitx/cli", "TestOptimizedBinaryAcceptance")
EXIT = (PREFIX + "exitx/cli", "TestReleaseArtifact")
OTHER = (PREFIX + "other", "TestOther")
SECRET = "隐私原文不得出现在报告中"


def save(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data), encoding="utf-8")
    return str(path)


def emit(path, events):
    path.parent.mkdir(parents=True, exist_ok=True)
    content = b"".join(json.dumps(e).encode("utf-8") + b"\n" for e in events)
    path.write_bytes(content)
    return hashlib.sha256(content).hexdigest()


def terminal(key, action):
    return dict(Package=key[0], Test=key[1], Action=action)


def module(root, side, passes=(), skips=(), mismatch=False):
    folder = root/side
    data = dict(schema=1, source=dict(sha=SHA), platform=side, target=side+"/amd64", status="passed", commands=[])
    for scope in ("test", "race"):
        events = [terminal(OTHER, "pass")] + [terminal(k, "pass") for k in passes]
        if scope == "test":
            events.append(terminal(HEAP, "pass"))
        count = len(events)
        rows = []
        for key in skips:
            text = SECRET if mismatch else AUDIT["RULES"].get(key, (None, SECRET))[1]
            message = "    file_test.go:33: " + text + "\n"
            events.extend([dict(terminal(key, "output"), Output=message), terminal(key, "skip")])
            rows.append(dict(package=key[0], test=key[1], output=message))
        data[scope] = dict(counts=dict(skip=len(rows), **{"pass": count}), skips=rows,
                           excluded=HEAP[1] if scope == "race" else None)
        digest = emit(folder/(scope + ".stdout"), events)
        data["commands"].append(dict(name=scope, exitCode=0, stdoutHash=digest))
    return save(folder/"report.json", data)


def optimized(root, side, tool="waitx", key=WAIT):
    folder = root/("optimized-" + side)
    proof = emit(folder/"commands/artifact-tests/stdout.bin", [terminal(key, "pass")])
    data = dict(platform=side, status="passed", sourceSha=SHA, tests={"pass": 1}, skips=[],
                artifacts=[dict(sourceSha=SHA, tool=tool, sha256="1"*64)],
                commands=[dict(name="artifact-tests", exitCode=0, files={"stdout.bin": proof})])
    return save(folder/"report.json", data)


def dedicated(root, name, status, helper):
    folder = root/name
    proof = emit(folder/"stdout.bin", [terminal(EXIT, status), dict(Package=EXIT[0], Action=status)])
    return save(folder/"report.json", dict(stdoutHash=proof, helper=helper*64, binaries={"exitx": "2"*64},
                                           results={"exitx": [status]}, rc=int(status == "fail"), skips=[]))


class SkipAudit(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory(prefix="skip-audit-")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def check(self, expected, *args):
        stream = StringIO()
        with redirect_stdout(stream), patch.object(sys, "argv", [str(SCRIPT), *args, "--json"]):
            code = AUDIT["main"]()
        text = stream.getvalue()
        self.assertNotIn(SECRET, text)
        self.assertNotIn(str(self.root), text)
        self.assertEqual(code, expected, text)
        report = json.loads(text)
        self.assertEqual(report["exit_code"], code)
        if "cases" in report:
            self.assertEqual(len(report["cases"]), sum(report["categories"].values()))
        return report

    def test_identity_and_peer(self):
        win = module(self.root, "windows", skips=[PLATFORM])
        linux = module(self.root, "linux", passes=[PLATFORM])
        result = self.check(0, win, linux)
        self.assertEqual(result["raw_skips"], 2)
        self.assertEqual(result["categories"]["platform"], 1)
        self.assertEqual(self.check(1, win, module(self.root, "linux"))["categories"]["unknown"], 1)
        self.assertEqual(self.check(1, win, module(self.root, "linux", skips=[PLATFORM]))["categories"]["both_skipped"], 1)
        altered = module(self.root, "windows", skips=[PLATFORM], mismatch=True)
        self.check(1, altered, module(self.root, "linux", passes=[PLATFORM]))

    def test_private_and_unknown(self):
        private = (PREFIX + SECRET, "TestWindows/" + SECRET)
        win = module(self.root, "windows", skips=[private, PLATFORM])
        linux = module(self.root, "linux", passes=[private, PLATFORM])
        result = self.check(1, win, linux)
        self.assertEqual(result["categories"]["unknown"], 1)
        self.assertEqual(result["unique_tests"], 2)

    def test_optimized(self):
        win, linux = [module(self.root, side, skips=[WAIT]) for side in AUDIT["PLATFORMS"]]
        self.assertEqual(self.check(10, win, linux)["cases"][0]["missing"], ["linux", "windows"])
        first = ["--optimized-windows", optimized(self.root, "windows")]
        self.assertEqual(self.check(10, win, linux, *first)["cases"][0]["missing"], ["linux"])
        self.check(10, win, linux, *first, "--optimized-linux", optimized(self.root, "linux", "other"))
        second = ["--optimized-linux", optimized(self.root, "linux")]
        result = self.check(0, win, linux, *first, *second)
        self.assertEqual(result["categories"]["artifact_verified"], 1)
        self.check(3, win, linux, *first, *first)

    def test_dedicated(self):
        win = module(self.root, "windows", skips=[EXIT])
        linux = module(self.root, "linux")
        prior = save(self.root/"index", dict(tools={"exitx": dict(sha256="2"*64)}))
        args = [win, linux, "--dedicated-source", SHA, "--prior-windows", prior, "--dedicated-windows",
                dedicated(self.root, "one", "fail", "1")]
        self.check(1, *args)
        args.extend(["--dedicated-windows", dedicated(self.root, "two", "pass", "3")])
        data = self.check(10, *args)
        self.assertEqual(data["dedicated"][0]["outcomes"], ["fail", "pass"])
        self.assertEqual(data["categories"]["artifact_verified"], 1)
        self.assertEqual(data["history"]["issues"][0]["classification"], "changed_context")
        setup = save(self.root/"setup", dict(exitCode=1, log=SECRET))
        data = self.check(10, *args, "--setup-failure-linux", setup)
        self.assertIn("setup_failed", [x["classification"] for x in data["history"]["issues"]])
        save(Path(prior), dict(tools={"exitx": dict(sha256="0"*64)}))
        self.check(3, *args)

    def test_evidence_integrity(self):
        win = module(self.root, "windows")
        linux = module(self.root, "linux")
        data = json.loads(Path(linux).read_text(encoding="utf-8"))
        self.check(3, win, save(Path(linux), dict(data, source={"sha": "1"*40})))
        self.check(1, win, save(Path(linux), dict(data, status="failed")))
        save(Path(linux), data)
        (self.root/"linux/test.stdout").write_bytes(b"")
        self.check(3, win, linux)
        (self.root/"linux/test.stdout").unlink()
        self.check(4, win, linux)
        data["test"]["counts"]["pass"] = 0
        module(self.root, "linux")
        self.check(3, win, save(Path(linux), data))

    def test_history(self):
        win, linux = [module(self.root, side) for side in AUDIT["PLATFORMS"]]
        first = dict(status="failed", sourceSha=SHA, setupSha256="2"*64, evidenceSha256="3"*64)
        second = dict(first, status="passed", evidenceSha256="4"*64)
        for last, code, label in [(second, 10, "flaky_candidate"), (dict(second, setupSha256="5"*64), 10, "changed_context"),
                                  (dict(second, status="failed"), 1, "unresolved"), (first, 3, None)]:
            case = dict(id=SECRET, platform="linux", scope="dotnet", attempts=[first, last])
            path = save(self.root/"history", dict(cases=[case]))
            data = self.check(code, win, linux, "--history", path)
            if label:
                self.assertEqual(data["history"]["issues"][0]["classification"], label)
                self.assertEqual(data["unique_tests"], 0)


if __name__ == "__main__":
    unittest.main()
