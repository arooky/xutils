"""从项目仓库的手动候选运行下载双平台原件。只用 Actions 只读令牌，不触发工作流。"""
import argparse
import io
import os
from pathlib import Path
import re
import stat
import tempfile
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import build_opener, HTTPRedirectHandler, Request
import zipfile

import delivery as d
from ci import p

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


def metadata(number):
    require(re.fullmatch("[1-9][0-9]*", number), "无效运行 ID")
    cfg = d.project()
    repo = cfg["repo"]
    run = request(repo, "runs/" + number)
    require(run["id"] == int(number) and run["event"] == "workflow_dispatch"
            and run["path"].partition("@")[0] == WORKFLOW and run["status"] == "completed"
            and run["conclusion"] == "success" and re.fullmatch("[a-f0-9]{40}", run["head_sha"]),
            "需要成功完成的双平台手动构建")
    for origin in (run["repository"], run["head_repository"]):
        require(origin and origin["full_name"] == repo and origin["id"] == cfg["source_id"]
                and origin["owner"]["id"] == cfg["owner_id"] and not origin["fork"],
                "构建来源与项目仓库不符")
    page = request(repo, f"runs/{number}/artifacts?name=release&per_page=2")
    require(page["total_count"] == len(page["artifacts"]) == 1, "未找到唯一的 release 工件")
    item = page["artifacts"][0]
    require(item["name"] == "release" and not item["expired"]
            and item["workflow_run"]["id"] == run["id"] and item["workflow_run"]["head_sha"] == run["head_sha"]
            and 0 < item["size_in_bytes"] <= 8 * p.LIMIT and re.fullmatch("sha256:[0-9a-f]{64}", item["digest"]),
            "工件已过期或来源、大小、摘要异常")
    return repo, run["head_sha"], item


def download(out, run, sha256=None):
    out = p.no_links(out)
    require(not out.exists(), "下载目标须为新目录")
    repo, commit, item = metadata(run)
    size = item["size_in_bytes"]
    raw = request(repo, f'artifacts/{item["id"]}/zip', size)
    require(len(raw) == size and "sha256:" + p.sha(raw) == item["digest"], "工件与 GitHub 记录不符")
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as work:
        stage = Path(work) / "release"
        stage.mkdir()
        with zipfile.ZipFile(io.BytesIO(raw)) as archive:
            require(len(archive.infolist()) == 3, "应包含两个平台的发行包及校验文件")
            for entry in archive.infolist():
                name = p.safe_name(entry.orig_filename)
                require("/" not in name and name == entry.filename and 0 < entry.file_size <= 4 * p.LIMIT
                        and stat.S_IFMT(entry.external_attr >> 16) in (0, stat.S_IFREG), "工件成员异常")
                d.save(stage / name, archive.read(entry))
        digest = p.sha((stage / SUMS).read_bytes())
        require(sha256 is None or sha256 == digest, "校验清单与指定摘要不符")
        d.check(stage, digest, expected_commit=commit)
        stage.rename(out)
    return digest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True, help="手动构建运行 ID")
    parser.add_argument("--sha256", help="工作流摘要中的 SHA256SUMS 文件摘要")
    parser.add_argument("--out", type=Path, required=True, help="保存三个正式附件的新目录")
    args = parser.parse_args()
    try:
        print(download(args.out, args.run, args.sha256))
    except (ValueError, OSError, zipfile.BadZipFile, KeyError, TypeError) as error:
        parser.error(str(error))
