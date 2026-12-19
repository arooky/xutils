"""核对交付审核件。联网步骤要求明确批准的摘要、正式签名指纹和公开仓库编号。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tarfile
import tempfile
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import build_opener, HTTPRedirectHandler, Request

import delivery as d

p = d.p
LIMIT = 950_000_000
TRANSFER = "pages-stage.tar"
IMMUTABLE = re.compile(r"(downloads/[a-z0-9-]+/\d+\.\d+\.\d+/(?:linux-x64\.tar\.gz|windows-x64\.zip)"
                       r"|apt/pool/main/x/xutils-[a-z0-9]+_\d+\.\d+\.\d+-\d+_(?:amd64|all)\.deb)")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def assets(version):
    return {"SHA256SUMS", f"xutils-{version}-windows-x64.zip", f"xutils-{version}-linux-x64.tar.gz"}


def inspect(root, digest):
    raw = (root / "review.json").read_bytes()
    require(p.sha(raw) == digest, "审核件摘要不匹配，请重新核对预览")
    info = p.loads(raw)
    cfg = d.configuration(info["version"])
    require(info["repository"] == cfg["repo"], "发行目标不匹配")
    actual = d.digests(root)
    del actual["review.json"]
    require(actual == info["files"], "审核后文件发生变化")
    require({f.name for f in (root / "assets").iterdir()} == assets(info["version"]), "附件必须为双端套件和校验文件")
    expected_repo = {"README.md", "INSTALL.md", "LICENSE"} | {f"bucket/{n}.json" for n in d.TOOLS | {"xutils-all"}}
    expected_repo.update(f"tools/{n}.md" for n in d.TOOLS)
    expected_repo.update(f"schemas/{n}-output.schema.json" for n in d.SCHEMAS)
    require(set(d.digests(root / "repo")) == expected_repo, "公开仓库包含未经确认的文件或缺少手册、许可和软件清单")
    for path in (root / "assets", root / "site/downloads"):
        sums = "".join(f"{v}  {k}\n" for k, v in d.digests(path).items() if k != "SHA256SUMS")
        require((path / "SHA256SUMS").read_bytes() == sums.encode(), "下载校验清单不匹配")
    site = {n[5:]: v for n, v in actual.items() if n.startswith("site/")}
    expected = {"index.html", "downloads/SHA256SUMS", "apt/xutils.gpg", "apt/xutils.sources",
                "apt/dists/stable/InRelease", "apt/dists/stable/Release", "apt/dists/stable/Release.gpg",
                "apt/dists/stable/main/binary-amd64/Packages", "apt/dists/stable/main/binary-amd64/Packages.gz"}
    for tool in sorted(d.TOOLS | {"xutils-all"}):
        all_tools = tool == "xutils-all"
        version = info["version"] if all_tools else d.ci.source_version(tool)
        base = f"downloads/{tool}/{version}/"
        win = base + "windows-x64.zip"
        expected.add(win)
        if not all_tools:
            expected.add(base + "linux-x64.tar.gz")
        expected.add("apt/pool/main/x/" + (f"xutils-all_{version}-1_all.deb" if all_tools
                                             else f"xutils-{tool}_{version}-1_amd64.deb"))
        row = p.loads((root / f"repo/bucket/{tool}.json").read_bytes())
        require(row["version"] == version and row["architecture"]["64bit"] ==
                {"url": cfg["site_url"] + "/" + win, "hash": site[win]}, "Scoop 清单不匹配 " + tool)
        if all_tools:
            require(row["depends"] == sorted("xutils/" + n for n in d.TOOLS), "Scoop 依赖不全")
    require(set(site) == expected, "下载站点出现缺失或多余文件")
    packages = (root / "site/apt/dists/stable/main/binary-amd64/Packages").read_text("utf-8")
    require(packages.count("Package: xutils-") == 31, "APT 索引不完整")
    for block in packages.strip().split("\n\n"):
        row = dict(line.split(": ", 1) for line in block.splitlines() if not line.startswith(" ") and ": " in line)
        require(site["apt/" + row["Filename"]] == row["SHA256"], "APT 文件哈希不符")
    return info, cfg, site


def verify_production(root, info, fingerprint):
    require(info["production"] is True and info.get("local_paths") == [] and re.fullmatch(r"[A-F0-9]{40}", fingerprint)
            and info["fingerprint"] == fingerprint, "拒绝预览件、试用密钥或未核准的指纹")
    apt = root / "site/apt"
    keyring = (apt / "xutils.gpg").resolve()
    dist = apt / "dists/stable"
    with tempfile.TemporaryDirectory() as temp:
        result = subprocess.check_output(["gpg", "--homedir", temp, "--batch", "--with-colons",
                                          "--show-keys", keyring], timeout=30).decode()
        require("xutils private test only" not in result and result.count("pub:") == 1 and
                next(line.split(":")[9] for line in result.splitlines() if line.startswith("fpr:")) == fingerprint,
                "必须使用唯一的正式公钥")
        for files in [(dist / "InRelease",), (dist / "Release.gpg", dist / "Release")]:
            subprocess.run(["gpgv", "--homedir", temp, "--keyring", keyring, *files], check=True, timeout=30)
    cfg = d.configuration(info["version"])
    guide = (root / "repo/INSTALL.md").read_bytes()
    require(guide == d.install_guide(cfg, "https://github.com/" + cfg["repo"], fingerprint).encode()
            and fingerprint.encode() in guide, "安装指南与正式软件源或指纹不匹配")


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def api(repo, endpoint="", obj=None, *, method=None, attachment=None):
    host = "api.github.com"
    headers = {"Accept": "application/vnd.github+json", "Authorization": "Bearer " + os.environ["XUTILS_RELEASE_TOKEN"]}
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


def remote(cfg):
    repo = cfg["repo"]
    target = api(repo)
    require(str(target["id"]) == os.environ.get("XUTILS_RELEASE_ID") and target["id"] != cfg["source_id"]
            and target["owner"]["id"] == cfg["owner_id"] and target["full_name"] == repo
            and target["visibility"] == "public" and target["default_branch"] == "main" and not target["fork"],
            "未核准的分发仓库")
    head = api(repo, "/git/ref/heads/main")["object"]["sha"]
    def get(name):
        item = api(repo, "/contents/" + name + "?ref=" + head)
        return base64.b64decode(item["content"])
    wanted = (d.ROOT / "docs/distribution/pages.yml.in").read_bytes().replace(b"@REPO@", repo.encode())
    require(get(".github/workflows/pages.yml").splitlines() == wanted.splitlines(), "Pages 工作流与已审核模板不同")
    try:
        state = p.loads(get("release-state.json"))
    except HTTPError as error:
        if error.code != 404 or api(repo, "/tags?per_page=1"):
            raise
        state = {}
    history, previous = {}, ""
    if state.get("registry"):
        previous = state["registry"]
        data = get("registry.json")
        require(p.sha(data) == previous, "远端登记与上一次发布不一致")
        history = p.loads(data)
    return head, history, previous, state


def retained(history, site):
    keep = {}
    current = {n.split("/")[1]: tuple(map(int, n.split("/")[2].split(".")))
               for n in site if n.startswith("downloads/") and IMMUTABLE.fullmatch(n)}
    for name, digest in history.items():
        require(IMMUTABLE.fullmatch(name) and re.fullmatch("[a-f0-9]{64}", digest), "历史包登记格式错误")
        if name.startswith("downloads/"):
            _, tool, version, _ = name.split("/")
            old = tuple(map(int, version.split(".")))
            require(tool in current and (current[tool] > old if tool == "xutils-all" else current[tool] >= old),
                    "已发布套件日期重复或单品版本发生倒退 " + name)
        if name in site:
            require(site[name] == digest, "同一版本的已发布文件不能被替换 " + name)
        else:
            keep[name] = digest
    return keep


def download(url, digest):
    with build_opener(NoRedirect).open(url, timeout=60) as stream:
        data = stream.read(p.LIMIT + 1)
    require(len(data) <= p.LIMIT and p.sha(data) == digest, "线上文件校验失败 " + url)
    return data


def pages_tar(root, output, site, keep, base):
    import io
    total = 0
    with tarfile.open(output, "x", format=tarfile.USTAR_FORMAT) as archive:
        for name, digest in sorted((site | keep).items()):
            data = (root / "site" / name).read_bytes() if name in site else download(base + "/" + name, digest)
            total += len(data)
            require(total <= LIMIT and p.sha(data) == digest, "站点超出容量或文件出现变化")
            info = tarfile.TarInfo(p.safe_name(name))
            info.size = len(data)
            info.mode = 0o644
            archive.addfile(info, io.BytesIO(data))
    with output.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check_draft(release, tag, title, notes, expected):
    require(release["draft"] and not release["prerelease"] and release["tag_name"] == tag and release["name"] == title
            and release["body"].splitlines() == notes.splitlines(), "远端草稿内容与核准内容不同")
    observed = {item["name"]: item["digest"] for item in release["assets"]}
    require(len(observed) == len(release["assets"]) and observed == expected, "远端附件或摘要不匹配")


def checked(root, info, name):
    data = p.no_links(root / p.safe_name(name)).read_bytes()
    require(p.sha(data) == info["files"][name], "待发送的内容已变化 " + name)
    return data


def advance(repo, head, metadata, message):
    parent = api(repo, "/git/commits/" + head)["tree"]["sha"]
    tree = api(repo, "/git/trees", dict(base_tree=parent, tree=[
        dict(path=name, mode="100644", type="blob", content=value) for name, value in metadata.items()]))["sha"]
    if tree == parent:
        return head
    commit = api(repo, "/git/commits", dict(message=message, parents=[head], tree=tree))["sha"]
    # 无强推。两个进程从同一分支出发，只有首个快进提交能占用本次发行。
    api(repo, "/git/refs/heads/main", dict(sha=commit, force=False), method="PATCH")
    return commit


def submit(args, root, info, cfg, site):
    require(args.approved == cfg["repo"] + "@" + info["version"], "须明确批准本次发行目标和版本")
    verify_production(root, info, os.environ.get("XUTILS_APT_FINGERPRINT", "").upper())
    head, history, previous, state = remote(cfg)
    repo, base, version = cfg["repo"], cfg["site_url"], info["version"]
    require(not state or state["fingerprint"] == info["fingerprint"], "公钥变更需要单独安排轮换")
    pending = state.get("pending")
    require(not pending or pending["approval"] == args.sha256, "另一批次已在发布，须先完成或人工核实恢复")
    require(previous == info["registry_sha256"], "须基于上一版登记复用未更版的单品")
    keep = retained(history, site)
    tag, title = "xutils-v" + version, "xutils " + version
    notes = checked(root, info, "RELEASE.md").decode()
    expected = {n: "sha256:" + info["files"]["assets/" + n] for n in assets(version)}
    require(not api(repo, "/git/matching-refs/tags/" + tag), "标签已存在，须核对已发布状态")
    with tempfile.TemporaryDirectory() as temp:
        transfer = Path(temp) / TRANSFER
        digest = pages_tar(root, transfer, site, keep, base)
        if args.action == "draft" and not pending:
            release = api(repo, "/releases", dict(tag_name=tag, target_commitish=head, name=title,
                                                  body=notes, draft=True, prerelease=False))
            number = release["id"]
            print("已创建草稿", number, flush=True)
            for name in sorted(expected):
                data = checked(root, info, "assets/" + name)
                api(repo, f"/releases/{number}/assets?name=" + quote(name), attachment=data)
            data = transfer.read_bytes()
            require(p.sha(data) == digest, "中转站点发生变化")
            api(repo, f"/releases/{number}/assets?name=" + TRANSFER, attachment=data)
            check_draft(api(repo, f"/releases/{number}"), tag, title, notes, expected | {TRANSFER: "sha256:" + digest})
            pending = dict(id=number, approval=args.sha256, site=digest, version=version)
            state = dict(fingerprint=info["fingerprint"], registry=previous, pending=pending)
            head = advance(repo, head, {"release-state.json": json.dumps(state, sort_keys=True)},
                           "登记已核准的 " + title + " 站点和草稿")
        require(pending and pending["site"] == digest and pending["version"] == version, "必须继续同一已核准的草稿")
        number = pending["id"]
        endpoint = f"/releases/{number}"
        release = api(repo, endpoint)
        if args.action == "draft":
            check_draft(release, tag, title, notes, expected | {TRANSFER: "sha256:" + digest})
            api(repo, "/actions/workflows/pages.yml/dispatches",
                dict(ref="main", inputs=dict(draft_id=str(number), site_sha256=digest)))
            print("已请求部署已核准站点。核实 Pages 后以 finish 和相同审核件完成发行。", number)
            return
        require(args.draft_id == number, "须指定已登记的草稿 ID")
        transfer_id = next((a["id"] for a in release["assets"] if a["name"] == TRANSFER), None)
        check_draft(release, tag, title, notes, expected | ({TRANSFER: "sha256:" + digest} if transfer_id else {}))
        for name, value in (site | keep).items():
            download(base + "/" + name, value)
        if transfer_id:
            api(repo, f"/releases/assets/{transfer_id}", method="DELETE")
        check_draft(api(repo, endpoint), tag, title, notes, expected)
        metadata = {n[5:]: checked(root, info, n).decode() for n in info["files"] if n.startswith("repo/")}
        head = advance(repo, head, metadata, f"发布 {title}，更新下载说明和 Scoop 软件源")
        require(not api(repo, "/git/matching-refs/tags/" + tag), "标签已被其他操作占用")
        final = api(repo, endpoint, dict(draft=False, target_commitish=head, make_latest="true"), method="PATCH")
        require(not final["draft"] and final["id"] == number, "须人工核对发布结果")
        check_draft(dict(final, draft=True), tag, title, notes, expected)
        ref = api(repo, "/git/ref/tags/" + tag)["object"]
        require(ref["type"] == "commit" and ref["sha"] == head, "远端标签未指向审核过的发行提交")
        records = json.dumps({k: v for k, v in (site | keep).items() if IMMUTABLE.fullmatch(k)},
                             sort_keys=True, indent=2) + "\n"
        state = dict(fingerprint=info["fingerprint"], registry=p.sha(records.encode()), version=version)
        advance(repo, head, {"registry.json": records, "release-state.json": json.dumps(state, sort_keys=True)},
                f"登记 {title} 的版本化文件和摘要")
        print(final["html_url"], "registry_sha256", state["registry"])



def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["check", "draft", "finish"])
    parser.add_argument("--stage", required=True, type=Path)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--approved", help="经确认的 仓库名@套件日期")
    parser.add_argument("--draft-id", type=int)
    args = parser.parse_args()
    root = p.no_links(args.stage)
    info, cfg, site = inspect(root, args.sha256)
    if args.action == "check":
        print("已离线核对", info["version"], len(site), "个站点文件，正式签名标志", info["production"])
        return
    submit(args, root, info, cfg, site)


if __name__ == "__main__":
    main()
