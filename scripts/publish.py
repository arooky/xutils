"""仅处理主仓库的 GitHub Release 草稿及正式发布。不会修改源代码分支或软件源。"""
import argparse
import json
import os
from pathlib import Path
import re
from urllib.error import HTTPError
from urllib.request import build_opener, HTTPRedirectHandler, Request

import delivery as d

p = d.p


def require(ok, message):
    if not ok:
        raise ValueError(message)


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def api(repo, endpoint="", obj=None, *, method=None, attachment=None):
    host = "api.github.com"
    token = os.environ.get("XUTILS_RELEASE_TOKEN")
    require(token and not re.search(r"\s", token), "请通过 XUTILS_RELEASE_TOKEN 提供仅限当前仓库的发行令牌")
    headers = {"Accept": "application/vnd.github+json", "Authorization": "Bearer " + token}
    payload = None
    if attachment:
        host = "uploads.github.com"
        headers["Content-Type"] = "application/octet-stream"
        payload = attachment
    elif obj is not None:
        headers["Content-Type"] = "application/json"
        payload = json.dumps(obj).encode()
    request = Request(f"https://{host}/repos/{repo}{endpoint}", data=payload, method=method, headers=headers)
    with build_opener(NoRedirect).open(request, timeout=120) as response:
        raw = response.read()
    return p.loads(raw) if raw else None


def find_release(repo, tag):
    page = 1
    matches = []
    previous = False
    version = tuple(map(int, tag.removeprefix("xutils-v").split(".")))
    while True:
        releases = api(repo, f"/releases?per_page=100&page={page}")
        matches.extend(r for r in releases if r["tag_name"] == tag)
        for release in releases:
            match = re.fullmatch("xutils-v(" + p.SEMVER + ")", release["tag_name"])
            if match and not release["draft"] and not release["prerelease"]:
                previous |= tuple(map(int, match[1].split("."))) < version
        if len(releases) < 100:
            break
        page += 1
    require(len(matches) <= 1, "同一标签存在多份发行记录")
    return (matches[0] if matches else None), previous


def check_tag(repo, tag, commit, *, required=False):
    try:
        ref = api(repo, "/git/ref/tags/" + tag)["object"]
    except HTTPError as error:
        error.close()
        if required or error.code != 404:
            raise
        return
    if ref["type"] == "tag":
        ref = api(repo, "/git/tags/" + ref["sha"])["object"]
    require(ref["type"] == "commit" and ref["sha"] == commit, "标签已指向其他对象，拒绝移动")


def check_assets(repo, number, expected):
    rows = api(repo, f"/releases/{number}/assets?per_page=100")
    observed = {row["name"]: row.get("digest") for row in rows}
    require(len(rows) == len(observed) < 100 and all(row["state"] == "uploaded" for row in rows)
            and observed.items() <= expected.items(), "远端附件重复、状态异常或摘要不符，拒绝覆盖")
    return expected.keys() - observed.keys()


def submit(action, directory, digest):
    info = d.check(directory, digest)
    version, commit = info["version"], info["commit"]
    cfg = d.configuration(version)
    repo = cfg["repo"]
    tag, title = "xutils-v" + version, "xutils " + version
    sums = (directory / "SHA256SUMS").read_bytes()
    require(p.sha(sums) == digest, "校验文件发生变化")
    expected = {name: "sha256:" + value for value, name in
                (line.split("  ") for line in sums.decode().splitlines())}
    expected["SHA256SUMS"] = "sha256:" + digest
    target = api(repo)
    require(target["id"] == cfg["source_id"] and target["owner"]["id"] == cfg["owner_id"]
            and target["full_name"] == repo and target["visibility"] == "public" and not target["fork"],
            "正式发行只允许已公开的项目主仓库")
    check_tag(repo, tag, commit)
    release, update = find_release(repo, tag)
    notes = d.release_notes(cfg, update)
    if not release:
        require(action == "draft", "请先创建并核对发行草稿")
        release = api(repo, "/releases", dict(tag_name=tag, target_commitish=commit, name=title,
                                             body=notes, draft=True, prerelease=False))
        require(release["draft"] is True, "未返回草稿")
    number = release["id"]

    def identity(item):
        require(item["id"] == number and item["tag_name"] == tag and item["name"] == title
                and item["target_commitish"] == commit and item["prerelease"] is False
                and item["body"].splitlines() == notes.splitlines(), "发行目标或说明发生变化")

    identity(release)
    missing = check_assets(repo, number, expected)
    if action == "draft" and release["draft"]:
        for name in sorted(missing):
            data = p.no_links(directory / name).read_bytes()
            require("sha256:" + p.sha(data) == expected[name], "附件内容发生变化 " + name)
            api(repo, f"/releases/{number}/assets?name=" + name, attachment=data)
        require(not check_assets(repo, number, expected), "草稿附件仍然不全")
        return f"草稿已核对 {tag}，发行 ID {number}"
    require(not missing, "草稿缺少附件，请先重试 draft")
    if release["draft"]:
        require(action == "finish", "需要明确指定 finish 才能发布")
        release = api(repo, f"/releases/{number}", dict(draft=False, target_commitish=commit), method="PATCH")
        identity(release)
        require(not release["draft"] and not check_assets(repo, number, expected), "发布结果不完整")
    check_tag(repo, tag, commit, required=True)
    return f"已发布 {tag}，发行 ID {number}"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["draft", "finish"])
    parser.add_argument("--out", required=True, type=Path, help="本地三个发行附件所在目录")
    parser.add_argument("--sha256", required=True, help="已核对的 SHA256SUMS 摘要")
    args = parser.parse_args()
    try:
        print(submit(args.action, args.out, args.sha256))
    except (ValueError, OSError, TypeError, KeyError) as error:
        parser.error(str(error))
