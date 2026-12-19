"""从指定的私仓候选运行下载双平台原件。只用 Actions 只读令牌，不触发工作流。"""
import argparse
from datetime import datetime, timezone
import io
import os
from pathlib import Path
import re
import stat
import subprocess
import tempfile
import tomllib
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import build_opener, HTTPRedirectHandler, Request
import zipfile

from ci import ROOT, p

WORKFLOW = ".github/workflows/candidate.yml"
SUMS = "SHA256SUMS"


def require(valid, message):
    if not valid:
        raise ValueError(message)


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def request(repo, endpoint, size=None):
    """只向 API 发送凭据。仅工件下载允许一次跳转，并新建无凭据的 GET。"""
    require(re.fullmatch(r"[A-Za-z0-9-]+/[A-Za-z0-9_.-]+", repo), "无效源码仓库名")
    token = os.environ.get("XUTILS_ACTIONS_TOKEN")
    require(token and not re.search(r"\s", token), "请通过 XUTILS_ACTIONS_TOKEN 提供仅限源码仓库的 Actions 只读令牌")
    opener = build_opener(NoRedirect)
    url = f"https://api.github.com/repos/{repo}/actions/{endpoint}"
    req = Request(url, headers={"Accept": "application/vnd.github+json"})
    req.add_unredirected_header("Authorization", "Bearer " + token)
    try:
        try:
            response = opener.open(req, timeout=30)
        except HTTPError as redirect:
            with redirect:
                if not size or redirect.code != 302:
                    raise
                location = redirect.headers.get("Location", "")
                parsed = urlsplit(location)
                require(parsed.scheme == "https" and re.fullmatch(
                    r"[a-z0-9.-]+\.(blob\.core\.windows\.net|githubusercontent\.com)", parsed.netloc),
                    "拒绝非可信的工件下载地址")
                response = opener.open(Request(location), timeout=120)
        with response:
            limit = size if size else 1024 * 1024
            data = response.read(limit + 1)
            require(response.status == 200 and len(data) <= limit, "工件或 API 响应异常、过大")
    except HTTPError as exc:
        raise ValueError(f"候选读取失败，HTTP {exc.code}，请核对权限、运行 ID 和工件期限") from None
    except OSError:
        raise ValueError("候选读取失败，请检查网络连接") from None
    return data if size else p.loads(data)


def source_commit():
    env = {k: v for k, v in os.environ.items() if not k.startswith(("GIT_", "GH_", "GITHUB_", "XUTILS_"))}

    def git(*args):
        return subprocess.check_output(["git", "--no-optional-locks", *args], cwd=ROOT, env=env,
                                       text=True, timeout=30).strip()

    head, master = git("rev-parse", "HEAD", "refs/heads/master").splitlines()
    require(head == master and re.fullmatch("[a-f0-9]{40}", head) and not git("status", "--porcelain"),
            "请使用干净且与候选提交一致的本地主干，输出放在 dist/ 或仓库外")
    return head


def valid_id(value):
    return type(value) is int and 0 < value < 2**53


def same_id(value, expected):
    return valid_id(value) and value == expected


def unexpired(item):
    try:
        deadline = datetime.fromisoformat(item.get("expires_at"))
    except (TypeError, ValueError):
        return False
    return item.get("expired") is False and deadline.tzinfo and deadline > datetime.now(timezone.utc)


def metadata(number, pinned):
    require(isinstance(number, str) and re.fullmatch("[1-9][0-9]{0,15}", number)
            and valid_id(int(number)), "无效运行 ID")
    require(isinstance(pinned, str) and re.fullmatch("[0-9a-f]{64}", pinned), "缺少可信的 SHA256SUMS 摘要")
    cfg = tomllib.loads((ROOT / "distribution.toml").read_text("utf-8"))
    repo, source, owner = cfg["source_repo"], cfg["source_id"], cfg["owner_id"]
    require(valid_id(source) and valid_id(owner) and repo != cfg["repo"], "源码仓库配置无效")
    sha = source_commit()
    workflow = request(repo, "workflows/candidate.yml")
    run = request(repo, "runs/" + number)
    require(workflow["path"] == WORKFLOW and valid_id(workflow["id"]) and same_id(run["workflow_id"], workflow["id"])
            and run["path"] in (WORKFLOW, WORKFLOW + "@master", WORKFLOW + "@refs/heads/master"), "来源工作流不符")
    require(same_id(run["id"], int(number)) and run["event"] == "workflow_dispatch" and run["head_branch"] == "master"
            and run["head_sha"] == sha and run["status"] == "completed" and run["conclusion"] == "success"
            and same_id(run["run_attempt"], 1),
            "仅接受当前主干首次运行即成功的手动候选")
    for origin in (run["repository"], run["head_repository"]):
        require(origin and origin["full_name"] == repo and same_id(origin["id"], source)
                and same_id(origin["owner"]["id"], owner) and origin["private"] is True and origin["fork"] is False,
                "候选必须来自指定的非派生私有仓库")

    artifacts = {}
    for rid in sorted(p.PLATFORMS):
        name = "portable-" + rid
        page = request(repo, f"runs/{number}/artifacts?name={name}&per_page=2")
        require(same_id(page["total_count"], 1) and len(page["artifacts"]) == 1, f"需要唯一的 {name} 工件")
        item = page["artifacts"][0]
        require(item["name"] == name and valid_id(item["id"]) and unexpired(item),
                f"{name} 身份无效或工件已过期")
        require(type(item["size_in_bytes"]) is int and 0 < item["size_in_bytes"] <= p.LIMIT
                and re.fullmatch(r"sha256:[0-9a-f]{64}", item.get("digest") or ""), f"{name} 大小或摘要无效")
        origin = item["workflow_run"]
        require(origin and same_id(origin["id"], int(number)) and origin["head_sha"] == sha
                and origin["head_branch"] == "master" and same_id(origin["repository_id"], source)
                and same_id(origin["head_repository_id"], source), "工件与运行来源不一致")
        artifacts[rid] = {key: item[key] for key in ("id", "size_in_bytes", "digest", "expires_at")}
    require(len({item["id"] for item in artifacts.values()}) == len(p.PLATFORMS), "工件 ID 重复")
    return dict(repository=repo, run_id=int(number), head_sha=sha, artifacts=artifacts)


def read_file(path, limit):
    f = p.no_links(path)
    require(f.is_file() and f.stat().st_nlink == 1, "候选须为独立普通文件")
    with f.open("rb") as stream:
        return stream.read(limit + 1)


def inspect(portable, origin, pinned, *, download):
    """从可信的外层 ZIP 取固定文件，既不按成员路径解压，也不执行候选内容。"""
    expected = {SUMS}
    checksums = bytearray()
    for rid, item in origin["artifacts"].items():
        outer = portable.parent / f"portable-{rid}.zip"
        size = item["size_in_bytes"]
        raw = (request(origin["repository"], f'artifacts/{item["id"]}/zip', size)
               if download else read_file(outer, size))
        require(len(raw) == size and "sha256:" + p.sha(raw) == item["digest"], f"{rid} 工件与 API 大小或摘要不符")
        filename = f"xutils-portable-{rid}.zip"
        expected.add(filename)
        with zipfile.ZipFile(io.BytesIO(raw)) as archive:
            require(sorted(archive.namelist()) == [SUMS, filename], "工件须恰含本平台便携包和校验清单")
            for entry in archive.infolist():
                require(entry.filename == entry.orig_filename and not entry.flag_bits & 1
                        and stat.S_IFMT(entry.external_attr >> 16) in (0, stat.S_IFREG)
                        and entry.compress_type in (zipfile.ZIP_DEFLATED, zipfile.ZIP_STORED)
                        and 0 < entry.file_size <= (1024 if entry.filename == SUMS else p.LIMIT),
                        "工件 ZIP 成员属性异常")
            sums = archive.read(SUMS)
            require(p.sha(sums) == pinned, f"{rid} 校验清单与外部固定摘要不符")
            data = archive.read(filename)
        checksums.extend(f"{p.sha(data)}  {filename}\n".encode("ascii"))
        if download:
            outer.write_bytes(raw)
            (portable / filename).write_bytes(data)
        else:
            require(read_file(portable / filename, len(data)) == data, f"{rid} 本地便携包与候选不符")
    require(p.sha(checksums) == pinned, "双平台便携包与固定校验清单不符")
    if download:
        (portable / SUMS).write_bytes(checksums)
    else:
        require({x.name for x in portable.iterdir()} == expected
                and read_file(portable / SUMS, 1024) == checksums, "本地校验清单或目录不符")


def verify(portable, run, sha256):
    """正式签名前重新核对运行状态、有效期与本地原件，无需再次下载。"""
    origin = metadata(run, sha256)
    inspect(p.no_links(portable), origin, sha256, download=False)
    return origin


def download(out, run, sha256):
    out = p.no_links(out)
    require(not out.exists(), "候选输出须为新目录")
    origin = metadata(run, sha256)
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as work:
        stage = Path(work) / "candidate"
        portable = stage / "portable"
        portable.mkdir(parents=True)
        inspect(portable, origin, sha256, download=True)
        stage.rename(out)
    return out / "portable"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True, help="候选运行 ID")
    parser.add_argument("--sha256", required=True, help="从可信运行摘要核实的 SHA256SUMS 文件摘要")
    parser.add_argument("--out", type=Path, required=True, help="保留原始工件和 portable/ 的新目录")
    args = parser.parse_args()
    try:
        print(download(args.out, args.run, args.sha256))
    except (ValueError, OSError, zipfile.BadZipFile, subprocess.SubprocessError, KeyError, TypeError) as error:
        parser.error(str(error) if type(error) is ValueError else "本地文件、Git 状态、API 响应或工件格式异常")
