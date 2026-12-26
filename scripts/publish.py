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
from urllib.error import HTTPError, URLError
from urllib.parse import quote, urlsplit
from urllib.request import build_opener, HTTPRedirectHandler, Request

import delivery as d

p = d.p
POOL = "apt/pool/main/x/"
APT_FILES = {"apt/xutils.gpg", "apt/xutils.sources", "apt/dists/stable/InRelease",
             "apt/dists/stable/Release", "apt/dists/stable/Release.gpg",
             "apt/dists/stable/main/binary-amd64/Packages", "apt/dists/stable/main/binary-amd64/Packages.gz"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def assets(version):
    return {"SHA256SUMS", f"xutils-{version}-windows-x64.zip", f"xutils-{version}-linux-x64.tar.gz"}


def check_snapshot(path, site, size):
    pending = site.copy()
    require(0 < size <= d.SITE_LIMIT, "站点大小异常")
    with tarfile.open(path, "r:") as archive:
        for item in archive:
            require(item.name in pending and item.isfile() and not item.issparse() and not item.linkname
                    and item.mode == 0o644 and 0 < item.size <= size, "站点归档成员异常")
            size -= item.size
            with archive.extractfile(item) as stream:
                require(hashlib.file_digest(stream, "sha256").hexdigest() == pending.pop(item.name),
                        "站点归档内容不一致 " + item.name)
    require(not pending and size == 0, "站点归档不完整")


def inspect(root, digest):
    raw = p.no_links(root / "review.json").read_bytes()
    require(p.sha(raw) == digest, "审核件摘要不匹配，请重新核对预览")
    info = p.loads(raw)
    require(info.get("local_paths") == [], "审核件未通过开发路径检查，请重新构建")
    version = info["version"]
    cfg = d.configuration(version)
    require(info["repository"] == cfg["repo"], "发行目标不匹配")
    actual = d.digests(root)
    del actual["review.json"]
    require(actual == info["files"], "审核后文件发生变化")
    versions = {t: d.ci.source_version(t) for t in d.TOOLS}
    locations = d.single_files(versions, version)
    expected = assets(version)
    require({k[7:] for k in actual if k.startswith("assets/")} == expected, "发行附件不完整或含多余文件")
    sums = "".join(f"{actual['assets/' + name]}  {name}\n" for name in sorted(expected - {"SHA256SUMS"}))
    require((root / "assets/SHA256SUMS").read_bytes() == sums.encode(), "下载校验清单不匹配")
    expected_repo = {f"bucket/{n}.json" for n in d.TOOLS | {"xutils-all"}}
    require({k[5:] for k in actual if k.startswith("repo/")} == expected_repo, "Scoop 清单缺失或含多余文件")
    registry = dict(version=version, fingerprint=info["fingerprint"],
                    files={name: actual[path] for name, path in locations.items()})
    require((root / "site/registry.json").read_bytes() == p.encoded(registry), "当前登记与单品不一致")
    site = {n[5:]: value for n, value in actual.items() if n.startswith("site/")}
    keep = info["retained"]
    require(info["registry_sha256"] or not keep, "首发不应保留前版文件")
    old_names = set()
    for name, value in keep.items():
        match = re.fullmatch(r"apt/pool/main/x/xutils-([a-z0-9]+)_(" + p.SEMVER + r")-1_(amd64|all)\.deb", name)
        if match:
            tool, old, arch = match.groups()
            require(arch == ("all" if tool == "all" else "amd64"), "保留包架构不符")
            key = "apt", tool
        else:
            match = re.fullmatch(r"downloads/([a-z0-9]+|xutils-all)/(" + p.SEMVER + r")/windows-x64\.zip", name)
            require(match, "保留包名称不符")
            tool, old = match.groups()
            tool = "all" if tool == "xutils-all" else tool
            key = "scoop", tool
        require(name not in locations and site.get(name) == value, "保留包摘要不符")
        require(tool in d.TOOLS | {"all"} and key not in old_names
                and tuple(map(int, old.split("."))) < tuple(map(int, versions.get(tool, version).split("."))),
                "仅保留上一版较低版本的软件包")
        old_names.add(key)
    require(set(site) == {"index.html", "apt/index.html", "registry.json", *APT_FILES, *keep, *locations},
            "软件源出现缺失或多余文件")
    for tool, v in (versions | {"xutils-all": version}).items():
        row = p.loads((root / f"repo/bucket/{tool}.json").read_bytes())
        url = d.windows.asset_url(cfg, tool, v)
        require(row["version"] == v and row["architecture"] == {
            "64bit": dict(url=url, hash=site[f"downloads/{tool}/{v}/windows-x64.zip"])}, "Scoop 清单不匹配 " + tool)
        if tool == "xutils-all":
            require("bin" not in row and row["depends"] == sorted("xutils/" + n for n in d.TOOLS), "Scoop 依赖不全")
        else:
            require(row.get("bin") == f"bin\\{tool}.exe", "Scoop 命令入口不匹配")
    require((root / "site/apt/xutils.sources").read_bytes() == d.linux.apt_source(cfg).encode(), "APT 来源不符")
    d.linux.verify_repository(root / "site/apt", info["fingerprint"], versions, version)
    check_snapshot(root / "site.tar", site, info["site_bytes"])
    return info, cfg, site


def verify_production(root, info, fingerprint):
    require(info["production"] is True and info.get("local_paths") == [] and re.fullmatch(r"[A-F0-9]{40}", fingerprint)
            and info["fingerprint"] == fingerprint, "拒绝预览件、试用密钥或未核准的指纹")
    cfg = d.configuration(info["version"])
    origin = info.get("origin") or {}
    require(origin.get("repository") == cfg["repo"] and type(origin.get("run_id")) is int
            and origin["run_id"] > 0 and re.fullmatch("[0-9a-f]{40}", origin.get("head_sha", ""))
            and set(origin.get("artifacts", {})) == set(p.PLATFORMS), "缺少正式候选来源")
    # inspect 已验证签名、完整指纹和所有索引，此处另拒绝本地预演密钥。
    with tempfile.TemporaryDirectory() as temp:
        result = subprocess.check_output(["gpg", "--no-options", "--homedir", temp, "--batch", "--with-colons",
                                          "--show-keys", root / "site/apt/xutils.gpg"], timeout=30)
        require(b"xutils private test only" not in result, "不得使用本地预览密钥")
    guide = checked(root, info, "site/apt/index.html")
    rendered = d.render_markdown({"apt": d.apt_guide(cfg, fingerprint)})["apt"]
    require(guide == d.apt_page(rendered).encode() and fingerprint.encode() in guide
            and checked(root, info, "site/index.html").count(rendered.encode()) == 1,
            "安装指南与正式软件源或指纹不匹配")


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


def remote(cfg):
    repo = cfg["repo"]
    target = api(repo)
    require(target["id"] == cfg["source_id"] and target["owner"]["id"] == cfg["owner_id"]
            and target["full_name"] == repo and target["visibility"] == "public"
            and target["default_branch"] == "master" and target["fork"] is False,
            "正式发行只允许已公开的项目主仓库")
    head = api(repo, "/git/ref/heads/master")["object"]["sha"]
    try:
        channel = api(repo, "/git/ref/heads/gh-pages")["object"]["sha"]
    except HTTPError as error:
        error.close()
        if error.code != 404:
            raise
        return head, None, b""
    item = api(repo, "/contents/registry.json?ref=" + channel)
    require(item["type"] == "file" and item["encoding"] == "base64", "软件源登记格式异常")
    return head, channel, base64.b64decode(item["content"])


class PublicAsset(HTTPRedirectHandler):
    """只为无凭据的正式附件请求接受 GitHub 的存储重定向。"""
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        target = urlsplit(newurl)
        previous = urlsplit(req.full_url)
        require(previous.netloc == "github.com" and "/releases/download/" in previous.path
                and target.scheme == "https" and target.netloc in {
                    "release-assets.githubusercontent.com", "objects.githubusercontent.com",
                    "github-releases.githubusercontent.com"}, "拒绝未知附件站点")
        return Request(newurl, method="GET")


class DigestMismatch(ValueError):
    """已取得文件，但内容与核准版本不同。"""


def download(url, digest):
    require(urlsplit(url).scheme == "https", "仅允许 HTTPS 下载")
    with build_opener(PublicAsset).open(url, timeout=60) as stream:
        data = stream.read(p.LIMIT + 1)
    if len(data) > p.LIMIT or p.sha(data) != digest:
        raise DigestMismatch("线上文件校验失败 " + url)
    return data


def release_for(repo, tag, previous):
    # 按标签查询会漏掉草稿。独立列出附件，避免只取到第一页。
    page = 1
    found, prior = [], []
    while True:
        rows = api(repo, f"/releases?per_page=100&page={page}")
        for row in rows:
            if row["tag_name"] == tag:
                found.append(row)
            else:
                require(not row["draft"], "有其他版本的草稿尚未处理")
                if row["tag_name"].startswith("xutils-v") and not row["prerelease"]:
                    prior.append(d.reuse._suite_date(row["tag_name"][8:]))
        if len(rows) < 100:
            break
        page += 1
    require(len(found) <= 1, "同一标签存在多份发行记录，请人工核实")
    if not found or found[0]["draft"]:
        last = d.reuse._suite_date(p.loads(previous)["version"]) if previous else None
        require(max(prior, default=None) == last, "最新正式发行与软件源登记不符，请先恢复上一版")
        require(not last or last < d.reuse._suite_date(tag[8:]), "套件日期必须晚于上一版")
    return found[0] if found else None


def check_assets(repo, number, expected):
    rows = api(repo, f"/releases/{number}/assets?per_page=100")
    observed = {row["name"]: row.get("digest") for row in rows}
    require(len(rows) == len(observed) < 100 and all(row["state"] == "uploaded" for row in rows)
            and observed.items() <= expected.items(), "远端附件重复、状态异常或摘要不符，拒绝覆盖")
    return expected.keys() - observed.keys()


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
    api(repo, "/git/refs/heads/master", dict(sha=commit, force=False), method="PATCH")
    return commit


def matches(repo, commit, metadata):
    """对照 Git 里的普通文件。允许上一步成功后客户端未收到回执。"""
    ref = api(repo, "/git/commits/" + commit)["tree"]["sha"]
    tree = api(repo, f"/git/trees/{ref}?recursive=1")
    require(not tree["truncated"], "无法完整核实仓库文件")
    blobs = {row["path"]: row["sha"] for row in tree["tree"] if row["mode"] == "100644"}
    for name, text in metadata.items():
        data = text.encode()
        blob = hashlib.sha1(f"blob {len(data)}\0".encode() + data, usedforsecurity=False).hexdigest()
        if blobs.get(name) != blob:
            return False
    return True


def check_history(previous, current, info):
    """上版只能被本次核准的内容取代，已提交本版时可直接从发行步骤继续。"""
    if previous == current:
        return True
    require((p.sha(previous) if previous else "") == info["registry_sha256"], "上一版登记与审核依据不符")
    if previous:
        old, new = p.loads(previous), p.loads(current)
        require(old["fingerprint"] == new["fingerprint"], "公钥变更需要单独安排轮换")
        missing = {}
        for name, value in old["files"].items():
            if name in new["files"]:
                require(new["files"][name] == value, "同一版本的已发布文件不能被替换 " + name)
            else:
                missing[name] = value
        require(missing == info["retained"], "保留文件必须与上一版登记一致")
    return False


def verify_site(base, site):
    for name, value in site.items():
        download(base + "/" + name, value)


def site_tree(repo, commit):
    ref = api(repo, "/git/commits/" + commit)["tree"]["sha"]
    tree = api(repo, f"/git/trees/{ref}?recursive=1")
    require(not tree["truncated"], "站点目录不完整")
    blobs = {}
    for row in tree["tree"]:
        if row["type"] == "tree":
            continue
        path = row["path"]
        package = re.fullmatch(r"downloads/([a-z0-9]+|xutils-all)/" + p.SEMVER + r"/windows-x64\.zip", path)
        deb = re.fullmatch(POOL + r"xutils-([a-z0-9]+)_" + p.SEMVER + r"-1_(?:amd64|all)\.deb", path)
        require(row["type"] == "blob" and row["mode"] == "100644" and (
            path in {".nojekyll", "index.html", "registry.json", "apt/index.html", *APT_FILES}
            or package and package[1] in d.TOOLS | {"xutils-all"}
            or deb and deb[1] in d.TOOLS | {"all"}), "站点有非发行文件，停止更新")
        blobs[path] = row["sha"]
    return blobs


def deploy_site(root, info, cfg, site, channel, number, head):
    """只在独立的 Pages 分支快进。所有文件准备就绪后一次更新引用。"""
    repo = cfg["repo"]
    old = site_tree(repo, channel) if channel else {}
    entries = []
    for name in sorted({*site, ".nojekyll"}):
        data = b"" if name == ".nojekyll" else checked(root, info, "site/" + name)
        sha = hashlib.sha1(f"blob {len(data)}\0".encode() + data, usedforsecurity=False).hexdigest()
        if old.get(name) != sha:
            require(info["origin"]["head_sha"] == head, "主干已经变化，停止部署")
            blob = api(repo, "/git/blobs", dict(content=base64.b64encode(data).decode(), encoding="base64"))
            require(blob["sha"] == sha, "软件源文件内容变化 " + name)
        entries.append(dict(path=name, mode="100644", type="blob", sha=sha))
    if old == {entry["path"]: entry["sha"] for entry in entries}:
        return
    tree = api(repo, "/git/trees", dict(tree=entries))["sha"]
    commit = api(repo, "/git/commits", dict(message=f"build(packages): 更新 xutils {info['version']} 软件源",
                 parents=[channel] if channel else [], tree=tree))["sha"]
    require(remote(cfg)[:2] == (info["origin"]["head_sha"], channel)
            and api(repo, "/releases/latest")["id"] == number, "主干、软件源或最新发行在准备期间发生变化")
    if channel:
        api(repo, "/git/refs/heads/gh-pages", dict(sha=commit, force=False), method="PATCH")
    else:
        api(repo, "/git/refs", dict(ref="refs/heads/gh-pages", sha=commit))
    require(api(repo, "/git/ref/heads/gh-pages")["object"]["sha"] == commit, "无法确认软件源提交")


def submit(args, root, info, cfg, site):
    repo, version = cfg["repo"], info["version"]
    require(args.approved == repo + "@" + version, "须明确批准本次发行目标和版本")
    verify_production(root, info, os.environ.get("XUTILS_APT_FINGERPRINT", "").upper())
    tag, title = "xutils-v" + version, "xutils " + version
    source = info["origin"]["head_sha"]
    notes = checked(root, info, "RELEASE.md").decode()
    registry = checked(root, info, "site/registry.json")
    expected = {n[7:]: "sha256:" + value for n, value in info["files"].items() if n.startswith("assets/")}
    require(set(expected) == assets(version), "仅允许两份整套包和校验清单")
    head, channel, previous = remote(cfg)
    current = check_history(previous, registry, info)
    release = release_for(repo, tag, previous)
    if not release or release["draft"]:
        require(not current and head == source, "候选提交与主干不一致或该版已部署")
        require(not any(r["ref"] == "refs/tags/" + tag for r in api(repo, "/git/matching-refs/tags/" + tag)),
                "远端标签已被占用，拒绝移动或覆盖")
    if not release:
        require(args.action == "draft", "未找到本次已审批的发行草稿")
        release = api(repo, "/releases", dict(tag_name=tag, target_commitish=source, name=title,
                                             body=notes, draft=True, prerelease=False))
        require(release["draft"] is True, "未返回草稿")
    number = release["id"]
    require(args.action == "draft" or args.release_id == number, "须指定同一份审核过的发行 ID")

    def identity(item):
        require(item["id"] == number and item["tag_name"] == tag and item["name"] == title
                and item["target_commitish"] == source and item["prerelease"] is False
                and item["body"].splitlines() == notes.splitlines(), "发行身份或说明发生变化")

    identity(release)
    missing = check_assets(repo, number, expected)
    if args.action == "draft" and release["draft"]:
        for name in sorted(missing, key=lambda n: (n != "SHA256SUMS", n)):
            data = checked(root, info, "assets/" + name)
            api(repo, f"/releases/{number}/assets?name=" + quote(name), attachment=data)
        require(not check_assets(repo, number, expected), "草稿附件仍然不全")
        print("草稿已核对，发行 ID", number)
        return
    require(not missing, "草稿缺少附件，请先按原审核件重试 draft")
    if release["draft"]:
        require(args.action == "finish", "只能在正式发行后更新渠道")
        release = api(repo, f"/releases/{number}", dict(draft=False, target_commitish=source, make_latest="true"),
                      method="PATCH")
        identity(release)
        require(release["draft"] is False and not check_assets(repo, number, expected), "发布结果不完整")
    ref = api(repo, "/git/ref/tags/" + tag)["object"]
    require(ref["type"] == "commit" and ref["sha"] == source, "正式标签没有指向已审核的源码提交")
    if args.action in ("finish", "draft"):
        print("已发布", tag, "发行 ID", number, "registry_sha256", p.sha(registry))
        return
    require(api(repo, "/releases/latest")["id"] == number, "只允许为最新正式版本更新渠道")
    if args.action == "site" or (args.action == "channels" and not current):
        deploy_site(root, info, cfg, site, channel, number, head)
        if args.action == "site":
            print("软件源提交已核对。待站点可用后运行 scoop，届时会先核对在线文件。")
            return
        if not channel:
            print("已创建 gh-pages。首次部署请在 Pages 设置中选择此分支的根目录。")
        # 首次写入分支和中断后重试走同一条路径，不假设 Pages 已经生效。
        head, channel, previous = remote(cfg)
        current = previous == registry
    require(current, "请先部署本版软件源")
    try:
        verify_site(cfg["site_url"], site)
    except (OSError, DigestMismatch) as error:
        if args.action != "channels":
            raise
        detail = str(error) if isinstance(error, DigestMismatch) else "未能读取线上软件源"
        if isinstance(error, HTTPError):
            detail += f"，HTTP {error.code}"
            error.close()
        raise ValueError(f"{detail}。未写入 Scoop，请核对 Pages 部署与网络，确认站点生效后重试 channels") from None
    bucket = {path[5:]: checked(root, info, path).decode()
              for path in info["files"] if path.startswith("repo/bucket/")}
    if args.action in ("scoop", "channels") and not matches(repo, head, bucket):
        require(head == source and remote(cfg) == (head, channel, previous)
                and api(repo, "/releases/latest")["id"] == number, "主干、软件源或发行已变化，停止更新 Scoop")
        head = advance(repo, head, bucket, f"chore(scoop): 更新 xutils {version} 的安装清单")
    require(matches(repo, head, bucket), "Scoop 尚未同步")
    if args.action == "channels":
        require(remote(cfg) == (head, channel, registry) and api(repo, "/releases/latest")["id"] == number,
                "核对期间主干、软件源或最新发行发生变化，请核实后再试")
    print("正式附件、标签、Scoop 清单及在线软件源均已核对")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["check", "draft", "finish", "channels", "scoop", "site", "verify"],
                        help="check 离线核验；draft 创建草稿，finish 正式发布，channels 部署软件源并同步 Scoop。"
                             "site 和 scoop 可分步操作，verify 只读核对线上结果")
    parser.add_argument("--stage", required=True, type=Path)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--approved", help="经确认的 仓库名@套件日期")
    parser.add_argument("--release-id", type=int)
    args = parser.parse_args()
    root = p.no_links(args.stage)
    info, cfg, site = inspect(root, args.sha256)
    if args.action == "check":
        print("已离线核对", info["version"], len(site), "个站点文件，正式签名标志", info["production"])
        return
    if args.action != "draft" and (not args.release_id or args.release_id < 1):
        parser.error("请用 --release-id 指定已核准的草稿编号")
    submit(args, root, info, cfg, site)


if __name__ == "__main__":
    try:
        main()
    except HTTPError as error:
        error.close()
        raise SystemExit(f"请求失败，HTTP {error.code}。请核对权限和远端状态，沿用原审核件重试当前步骤。") from None
    except (URLError, ConnectionError, TimeoutError):
        raise SystemExit("网络中断，远端操作可能已完成。请用原审核件重试当前步骤。") from None
    except ValueError as error:
        raise SystemExit(str(error)) from None
