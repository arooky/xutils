"""从同一提交的双平台构建生成正式附件，也可独立校验附件或预览页面。"""
import argparse
from datetime import date
import gzip
import hashlib
from html.parser import HTMLParser
import io
import json
from pathlib import Path
import re
import subprocess
import tarfile
import tempfile
import tomllib
import zipfile

import ci
from channels import privacy

p = ci.p
verify = ci.module("verify-download")
ROOT = ci.ROOT
RELINK = "materials/encx/relink/"
TOOLS = ci.versions.TOOLS
check_payload = verify.check_payload


def project():
    conf = tomllib.loads((ROOT / "distribution.toml").read_text(encoding="utf-8"))
    owner, name = conf["repo"].split("/")
    if (not re.fullmatch(r"[a-zA-Z0-9-]+/[a-zA-Z0-9-]+", conf["repo"])
            or conf["license"] != "MIT"):
        raise ValueError("无效发行身份")
    groups = conf["tools"]
    descriptions = {}
    if not groups or not all(isinstance(group, dict) and group for group in groups.values()):
        raise ValueError("缺少命令分组")
    for group, tools in groups.items():
        for tool, text in tools.items():
            if tool in descriptions:
                raise ValueError(f"命令重复登记 {tool}")
            if any(not isinstance(x, str) or not x.strip() or not x.isprintable() or
                   any(c in x for c in '|<>[]"\\`') for x in (group, text)):
                raise ValueError(f"命令说明须为单行纯文本 {tool}")
            descriptions[tool] = text
    if set(descriptions) != TOOLS or set(ci.DOTNET) | ci.CPP | ci.GO != TOOLS:
        raise ValueError("命令目录、版本索引与项目源码不符")
    return dict(conf, publisher=owner, site_url=f"https://{owner}.github.io/{name}", descriptions=descriptions)


def configuration(version):
    if not re.fullmatch(p.SEMVER, version) or len(version.split(".")[0]) != 4:
        raise ValueError("无效发行日期，请用不补零的 年.月.日")
    date(*(int(i) for i in version.split(".")))
    return dict(project(), suite_version=version)


def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("xb") as stream:
        stream.write(value.encode() if isinstance(value, str) else value)


def recipe(data):
    allowed = {"0002-Config-for-MSVC.patch", "0003-Add-export.patch", "0004-ModuleFileName.patch",
               "portfile.cmake", "usage", "vcpkg-cmake-wrapper.cmake", "vcpkg.json"}
    clean = io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(data)) as archive, zipfile.ZipFile(clean, "w") as rebuilt:
        if len(archive.namelist()) != len(allowed) or set(archive.namelist()) != allowed:
            raise ValueError("libiconv 端口文件有变化，须复核")
        hashes = {}
        for entry in archive.infolist():
            if entry.file_size > 256 * 1024 or entry.comment or entry.extra:
                raise ValueError("端口材料异常")
            content = archive.read(entry).decode("utf-8")
            rebuilt.writestr(zipfile.ZipInfo(entry.filename), content.encode(), zipfile.ZIP_DEFLATED)
            hashes[entry.filename] = p.sha(content.replace("\r\n", "\n").encode())
            if entry.filename == "portfile.cmake" and ci.LIBICONV_SHA512 not in content:
                raise ValueError("端口来源不符")
            if verify.portable.SECRET_PATTERN.search(content):
                raise ValueError("端口材料疑似含凭据")
        # 固定基线 libiconv 1.18#3 经 ci.cpp_release_options 映射路径、去除静态库版本资源。
        # 只归一化 Git 检出行尾。原始端口不能替代实际参与构建的配方。
        if p.sha(json.dumps(hashes, sort_keys=True).encode()) != "c0b4569cfe30e64b803b4233a21cecd765b702c638fe5f4054d98f2681c6f2df":
            raise ValueError("端口内容与审核的补丁和配方不一致")
    return clean.getvalue()


def portable_guide(rid):
    if rid not in p.PLATFORMS:
        raise ValueError("便携包平台无效")
    return (ROOT / f"docs/distribution/portable-{rid}.md").read_text("utf-8")


def export(bundle, stage):
    rows, license_data = verify.portable.verified_inputs(bundle)
    expected = {}
    for rid in sorted(p.PLATFORMS):
        files, expected[rid] = verify.portable.collect(bundle, rows, license_data, rid)
        if rid == "win-x64" and "encx" in TOOLS:
            del files[RELINK + "project-source.tar.gz"]
            del expected[rid][RELINK + "project-source.tar.gz"]
            files[RELINK + "port-recipe.zip"] = recipe(files[RELINK + "port-recipe.zip"])
            if hashlib.sha512(files[RELINK + "libiconv-source.tar.gz"]).hexdigest() != ci.LIBICONV_SHA512:
                raise ValueError("libiconv 源码不匹配")
            if files[RELINK + "relink.py"].splitlines() != (ROOT / "scripts/encx-relink.py").read_bytes().splitlines():
                raise ValueError("重链程序来源不符")
            files[RELINK + "README.zh-CN.md"] = """# Encx 与 GNU libiconv 1.18

允许修改 LGPL 2.1 库、重新链接应用，为调试库修改而逆向工程应用。
libiconv-source.tar.gz 是原始上游源码。port-recipe.zip 含实际构建所用的 vcpkg 配方及补丁。
重建静态库时请使用包内配方，保留编译路径映射并跳过 DLL 版本资源。
使用随附的应用对象和库，在 VS x64 Native Tools 中用 Python 运行本目录的 relink.py。
参数 --link、--iconv、--charset 和 --output 分别取 link.exe、替换用 iconv.lib、
同配置的 charset.lib 及新程序的绝对路径。原始静态包的 charset-debug.lib 保留历史文件名。
动态构建请同时提供兼容的 iconv-2.dll。完整许可在上一级 licenses 目录。
""".encode()
            for name in ("port-recipe.zip", "README.zh-CN.md"):
                expected[rid][RELINK + name] = p.sha(files[RELINK + name])
        files["README.zh-CN.md"] = portable_guide(rid).encode()
        expected[rid]["README.zh-CN.md"] = p.sha(files["README.zh-CN.md"])
        for name, data in files.items():
            save(stage / rid / name, data)
    privacy.inspect_payloads(stage)
    return expected


def files(root):
    for f in sorted(root.rglob("*")):
        if f.is_symlink():
            raise ValueError("交付目录内存在链接")
        if f.is_file():
            yield f.relative_to(root).as_posix(), f


def checksums(root):
    return "".join(f"{p.sha(f.read_bytes())}  {name}\n" for name, f in files(root))


def write_zip(path, entries):
    path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(path, "x") as archive:
        for name, data in entries:
            item = zipfile.ZipInfo(p.safe_name(name))
            item.create_system = 3
            item.external_attr = (0o100755 if name.endswith(".exe") else 0o100644) << 16
            archive.writestr(item, data, compress_type=zipfile.ZIP_DEFLATED)


def suite(root, out, version):
    out.mkdir()
    names = verify.asset_names(version)
    write_zip(out / names["win-x64"], ((name, path.read_bytes()) for name, path in files(root / "win-x64")))
    with ((out / names["linux-x64"]).open("xb") as stream,
          gzip.GzipFile(filename="", fileobj=stream, mode="wb", mtime=0, compresslevel=6) as compressed):
        with tarfile.open(fileobj=compressed, mode="w") as archive:
            for name, path in files(root / "linux-x64"):
                info = tarfile.TarInfo(name)
                info.mode = 0o755 if name.startswith("bin/") else 0o644
                info.size = path.stat().st_size
                with path.open("rb") as source:
                    archive.addfile(info, source)


def prepare(bundle, out, version):
    configuration(version)
    bundle, out = p.no_links(bundle), p.no_links(out)
    if out.exists() or out.is_relative_to(bundle):
        raise ValueError("请指定构建目录之外的新目录")
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
        root = Path(tmp)
        expected = export(bundle, root)
        assets = root / "release"
        suite(root, assets, version)
        for rid, name in verify.asset_names(version).items():
            extracted = root / "verify" / rid
            verify.unpack((assets / name).read_bytes(), rid, extracted)
            if {key: p.sha(path.read_bytes()) for key, path in files(extracted)} != expected[rid]:
                raise ValueError(f"{name} 与发行原件不一致")
        sums = checksums(assets)
        save(assets / "SHA256SUMS", sums)
        assets.rename(out)
    return p.sha(sums.encode())


def check(directory, digest, *, smoke=False, expected_commit=None):
    info = verify.verify(directory, digest, smoke=smoke, expected_commit=expected_commit, expected_tools=TOOLS)
    configuration(info["version"])
    return info


def apt_instructions(config):
    return (ROOT / "docs/distribution/apt.md.in").read_text("utf-8").replace("@SITE@", config["site_url"])


APT_START = "<!-- xutils:apt (scripts/dev.py sync-apt) -->"
APT_END = "<!-- /xutils:apt -->"
APT_PAGES = ("README.md", "docs/user/install.md")


def inline_apt(page, body):
    if page.count(APT_START) != 1 or page.count(APT_END) != 1 or page.index(APT_START) > page.index(APT_END):
        raise ValueError("APT 配置区间缺失、重复或顺序有误")
    before, rest = page.split(APT_START)
    return before + APT_START + "\n\n" + body.strip() + "\n\n" + APT_END + rest.split(APT_END)[1]


def sync_apt_docs(*, write=False):
    """GitHub 直接显示两个 Markdown 文件。只同步标记内的安装步骤。"""
    changes = {}
    pages = {ROOT / path: (ROOT / path).read_text("utf-8") for path in APT_PAGES}
    body = apt_instructions(project())
    for file, page in pages.items():
        updated = inline_apt(page, body)
        if updated != page:
            changes[file] = updated
    if changes and not write:
        raise ValueError("APT 说明与模板不符，请运行 python -B scripts/dev.py sync-apt")
    for file, updated in changes.items():
        file.write_text(updated, encoding="utf-8")


# 只有这一处已核对的掩码声明可以携带枚举和说明，也不能退回任意字符串。
URLX_PASSWORD_PATH = ("urlx-output.schema.json", "$defs", "result", "properties", "password")
URLX_MASKED_PASSWORD = {
    "enum": ["", "***"],
    "description": "非空密码显示为 ***，未提供或为空时显示空字符串。",
}


def schema_strings(value, *, path=()):
    if isinstance(value, dict):
        if "$ref" in value and not value["$ref"].startswith("#"):
            raise ValueError("公开 Schema 不允许依赖外部文件")
        for key, item in value.items():
            child = (*path, key)
            if key.lower() in verify.portable.SECRET_KEYS:
                expected = URLX_MASKED_PASSWORD if child == URLX_PASSWORD_PATH else {"type": "string"}
                if path[-1:] != ("properties",) or item != expected:
                    raise ValueError("公开 Schema 含敏感字段")
            yield key
            if key == "pattern" and isinstance(item, str):
                # 时间格式里的 \d\d:\d\d 是正则数字占位，不能把 d:\ 误判为盘符。
                item = re.sub(r"\\d(?=:\\d)", "[0-9]", item)
            yield from schema_strings(item, path=child)
    elif isinstance(value, list):
        for index, item in enumerate(value):
            yield from schema_strings(item, path=(*path, index))
    elif isinstance(value, str):
        yield value


def check_public_sources():
    """直接核对公开的源文件，不再复制出第二套手册。"""
    for path in (ROOT / "docs/user").rglob("*.md"):
        verify.portable.public_text(path.name, path.read_bytes())
    for path in (ROOT / "docs/schemas").glob("*.json"):
        doc = p.loads(path.read_bytes())
        strings = schema_strings(doc, path=(path.name,))
        verify.portable.public_text("schema.txt", "\n".join(strings).encode())


def markdown_prose(page):
    """检查页面导航时跳过注释和代码围栏内的示例。"""
    page = re.sub(r'<!--.*?(?:-->|\Z)', '', page, flags=re.S)
    prose, fence = [], None
    for line in page.splitlines():
        if fence:
            if re.fullmatch(r' {0,3}' + re.escape(fence[0]) + r'{' + str(len(fence)) + r',}\s*', line):
                fence = None
            continue
        opening = re.match(r' {0,3}(`{3,}|~{3,})(.*)$', line)
        if opening and (opening[1][0] != '`' or '`' not in opening[2]):
            fence = opening[1]
        else:
            prose.append(line)
    return '\n'.join(prose)


def heading_ids(page):
    # 手册内使用 Markdown 井号标题。
    return {re.sub(r"[^\w -]", "", title).lower().replace(" ", "-")
            for title in re.findall(r"^ {0,3}#{1,6}[ \t]+(.+?)\s*$", markdown_prose(page), re.M)}


class PageLinks(HTMLParser):
    """在渲染结果中检查相邻链接，保留句内引用、代码示例和分列的表格。"""
    blocks = {"p", "div", "li", "td", "th", "tr", "pre", "section", "article", "br", "hr",
              "h1", "h2", "h3", "h4", "h5", "h6", "summary", "details", "nav", "footer"}

    def __init__(self, name):
        super().__init__()
        self.name = name
        self.in_link = False
        self.line = []

    def finish_line(self):
        text = "".join(self.line)
        self.line.clear()
        if (re.search(r"\0[\s·•‧⋅|｜丨/／\\>»→—–:：+\-]*\0", text)
                or text.count("\0") > 1 and re.fullmatch(r"[\0\s、，,；;。]+", text)):
            raise ValueError(f"{self.name} 出现成排导航链接，请在对应操作处写明用途")

    def handle_starttag(self, tag, attrs):
        if tag in self.blocks:
            self.finish_line()
        elif tag == "a" and "href" in dict(attrs):
            self.line.append("\0")
            self.in_link = True

    def handle_endtag(self, tag):
        if tag == "a":
            self.in_link = False
        elif tag in self.blocks:
            self.finish_line()

    def handle_data(self, data):
        if not self.in_link:
            self.line.append(data)


def check_navigation(pages):
    for name, body in pages.items():
        parser = PageLinks(name)
        parser.feed(body)
        parser.close()
        parser.finish_line()


def page_text(text, config):
    return (text.replace("@REPO@", "https://github.com/" + config["repo"])
            .replace("@SITE@", config["site_url"]).replace("@VERSION@", config["suite_version"]))


def release_notes(config, update):
    version = config["suite_version"]
    folder = ROOT / "docs/distribution"
    path = folder / (f"updates/{version}.md" if update else "changes.md")
    if not path.is_file() or not (changes := path.read_text("utf-8").strip()):
        raise ValueError(f"请补充本次面向用户的更新说明 {path.name}")
    changes = page_text(changes, config)
    first = folder / "changes.md"
    if update and first.is_file() and changes.split() == page_text(first.read_text("utf-8"), config).split():
        raise ValueError("更新说明不能沿用首发文案")
    return changes + "\n"


def render_markdown(pages):
    # 使用 PowerShell 7 自带的 Markdig。在标准输入传递文档，不将正文作为脚本执行。
    script = """
$ErrorActionPreference = 'Stop'
$null = ConvertFrom-Markdown -InputObject 'x'
$b = [Markdig.MarkdownPipelineBuilder]::new()
$null = [Markdig.MarkdownExtensions]::UseAutoIdentifiers($b,[Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions]::GitHub)
$null = [Markdig.MarkdownExtensions]::UsePipeTables($b, $null)
$parser = $b.Build()
$pages = [Console]::In.ReadToEnd() | ConvertFrom-Json -AsHashtable
foreach ($key in @($pages.Keys)) { $pages[$key] = [Markdig.Markdown]::ToHtml($pages[$key], $parser, $null) }
[Console]::Write(($pages | ConvertTo-Json -Compress))
"""
    return json.loads(subprocess.check_output(
        ["pwsh", "-NoProfile", "-NonInteractive", "-Command", script],
        input=json.dumps(pages).encode(), timeout=40))


def html_page(title, body):
    return f"""<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline'">
<title>{title}</title><style>
body{{font:16px/1.7 system-ui,sans-serif;max-width:940px;padding:1rem 5%;margin:auto;color:#202935}}
a{{color:#065fbc}} h1,h2{{line-height:1.4;margin:1.4em 0 .5em}} h2,section{{border-top:1px solid #d5dce3;padding-top:1em}}
nav{{display:flex;gap:1.2rem;flex-wrap:wrap;margin-bottom:1rem}} section{{margin-top:2rem}}
code,pre{{background:#f4f6f8;border-radius:.35rem;padding:.12em .3em;overflow-wrap:anywhere}}
pre{{padding:1rem;overflow:auto}}table{{display:block;max-width:100%;overflow:auto;border-collapse:collapse}}
th,td{{text-align:left;border:1px solid #d5dce3;padding:.4rem .8rem}}tr:nth-child(even){{background:#f8fafc}}
</style><main>{body}</main></html>"""


def manuals(output, config, *, update=False):
    version = config["suite_version"]
    notes = release_notes(config, update)
    check_public_sources()
    pages = {"home": (ROOT / "README.md").read_text("utf-8"),
             "install": (ROOT / "docs/user/install.md").read_text("utf-8"),
             "notes": notes}
    index = page_text((ROOT / "docs/distribution/index.html.in").read_text("utf-8"), config)
    for marker, suffix in [("@WIN_SIZE@", "windows-x64.zip"), ("@LINUX_SIZE@", "linux-x64.tar.gz")]:
        archive = output / "assets" / f"xutils-{version}-{suffix}"
        index = index.replace(marker, f" ({archive.stat().st_size / 1_000_000:.1f} MB)" if archive.is_file() else "")
    sync_apt_docs()
    if index.count("@APT_GUIDE@") != 1:
        raise ValueError("下载页与安装指南中的 APT 入口不一致")
    pages["apt"] = apt_instructions(config)
    rendered = render_markdown(pages)
    index = index.replace("@APT_GUIDE@", rendered["apt"])
    check_navigation({**rendered, "index.html": index})
    for name, text in {**pages, "index": index}.items():
        if re.search(r"@[A-Z_]+@", text):
            raise ValueError(f"文档仍含模板标记 {name}")
        verify.portable.public_text(name + ".md", text.encode())
    save(output / "RELEASE.md", notes)
    save(output / "site/index.html", index)
    # 阅读副本只进入审核目录，源码仓的文档不在发布过程中重写。
    base = f'https://github.com/{config["repo"]}/blob/xutils-v{version}/'
    def local_links(page, prefix):
        def resolve(m):
            url = m[1]
            if url.startswith(("https:", "http:", "#")):
                return m[0]
            if url.startswith("docs/user/install.md"):
                return 'href="#' + (url.partition("#")[2] or "install") + '"'
            return f'href="{base}{prefix}{url}"'
        return re.sub('href="([^"]+)"', resolve, page)

    review = f"""<section id="home">{local_links(rendered["home"], "")}</section>
<section id="install">{local_links(rendered["install"], "docs/user/")}</section>
<section id="release"><h1>xutils {version}</h1>{rendered["notes"]}<p>在<a href="site/index.html">下载页</a>核对平台和附件。</p></section>"""
    save(output / "预览.html", html_page("xutils 发行预览", review))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    build = commands.add_parser("prepare", help="从完整构建生成正式套件")
    build.add_argument("--bundle", type=Path, required=True)
    validate = commands.add_parser("check", help="校验本地附件，可选运行本机程序")
    validate.add_argument("--sums-sha256", required=True)
    validate.add_argument("--commit", help="预期源码提交的完整 SHA")
    validate.add_argument("--smoke", action="store_true")
    preview = commands.add_parser("preview", help="预览文档、发行说明和下载页")
    preview.add_argument("--update", action="store_true", help="使用对应日期的更新说明")
    for command in (build, validate, preview):
        command.add_argument("--out", type=Path, required=True)
    for command in (build, preview):
        command.add_argument("--date", required=True, help="套件日期，年.月.日")
    args = parser.parse_args()
    try:
        if args.action == "prepare":
            print(prepare(args.bundle, args.out, args.date))
        elif args.action == "check":
            info = check(args.out, args.sums_sha256, smoke=args.smoke, expected_commit=args.commit)
            print(f"已核对 xutils {info['version']}，提交 {info['commit']}，每个平台 {len(info['tools'])} 个工具")
        else:
            manuals(args.out, configuration(args.date), update=args.update)
    except (ValueError, KeyError, TypeError, OSError, tarfile.TarError, zipfile.BadZipFile) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
