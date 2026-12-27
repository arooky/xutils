"""从正式 Windows 便携套件生成 Scoop 清单和新增的单品 ZIP。"""
import argparse
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import delivery

pkg = delivery.p
RELEASES = "https://github.com/arooky/scoop-xutils/releases/download/xutils-v"


def _files(payload, row):
    tool = row["tool"]
    exe = row["path"]
    data = (payload / exe).read_bytes()
    files = {exe: data, "LICENSE": (payload / "LICENSE").read_bytes(),
             "versions.json": pkg.encoded({"platform": "win-x64", "tools": [row]})}
    base = f"materials/{tool}"
    if not files["LICENSE"].strip():
        raise ValueError(f"{tool} 缺少项目许可")
    materials = delivery.verify.materials(payload, row, "win-x64")
    files.update({f"{base}/{name}": data for name, data in materials.items()})
    dependencies = pkg.loads(materials["dependencies.json"])
    imports = {row["library"].lower() for row in dependencies.get("imports", [])}
    required = imports & pkg.CPP_DLL.get(tool, {}).keys()
    if tool == "watchfile" and "libcrypto-3-x64.dll" not in required:
        raise ValueError("watchfile 缺少必要的 OpenSSL 依赖")
    dlls = {name: (payload / "bin" / name).read_bytes() for name in required}
    files.update({f"bin/{name}": data for name, data in dlls.items()})
    dll_note = "请保留 bin 内的 DLL。\n" if dlls else ""
    git_note = "请先安装 Git 并用 `git --version` 确认当前终端可以找到它。\n" if tool in ("gitrecent", "gitwhy") else ""
    files["README.zh-CN.md"] = f"""# {tool} {row['version']}（Windows x64）

核对下载包的 SHA256 后完整解压。在解压目录中运行以下 PowerShell 命令。

    .\\bin\\{tool}.exe --version
    .\\bin\\{tool}.exe --help

{dll_note}{git_note}系统要求、第三方来源和许可见 {base}/。项目许可见 LICENSE。
versions.json 记录源码提交和可执行文件的 SHA256。
""".encode()
    return files


def _reusable(bucket, versions):
    """先按上一版套装核对旧清单，再原样保留同版单品和套装。"""
    if bucket is None:
        return {}
    previous = {path.stem: path.read_bytes() for path in bucket.glob("*.json")}
    if "xutils-all" not in previous:
        raise ValueError("找不到已发布的 xutils-all 清单")
    expected = [f"xutils/{tool}" for tool in sorted(previous.keys() - {"xutils-all"})]
    if not expected or pkg.loads(previous["xutils-all"]).get("depends") != expected:
        raise ValueError("已发布的单品清单与原套装依赖不匹配")
    keep = {}
    for tool, version in versions.items():
        if tool not in previous:
            continue
        manifest = pkg.loads(previous[tool])
        old = manifest["version"]
        if not re.fullmatch(pkg.SEMVER, old) or tuple(map(int, old.split("."))) > tuple(map(int, version.split("."))):
            raise ValueError(f"{tool} 版本无效或低于已发布版本")
        if old != version:
            continue
        asset = manifest["architecture"]["64bit"]
        name = f"{tool}-{version}-windows-x64.zip"
        if (not re.fullmatch(rf"{re.escape(RELEASES)}{pkg.SEMVER}/{re.escape(name)}", asset["url"])
                or not re.fullmatch("[0-9a-f]{64}", asset["hash"])):
            raise ValueError(f"{tool} 已发布清单地址或摘要无效")
        keep[tool] = previous[tool]
    if "xutils-all" in keep and not previous.keys() == keep.keys() == versions.keys():
        raise ValueError("相同版本的套装不能变更单品或版本")
    return keep


def generate(payload: Path, out: Path, config: dict, bucket: Path | None = None) -> None:
    """输出完整 bucket 和本次需要上传的 assets，不改动原目录。"""
    tools = delivery.verify.read_manifest(payload, "win-x64")["tools"]
    versions = {row["tool"]: row["version"] for row in tools}
    if versions.keys() != config["descriptions"].keys():
        raise ValueError("请在对应发行提交中运行，工具清单与套件不符")
    date = config["suite_version"]
    keep = _reusable(bucket, {**versions, "xutils-all": date})
    manifests = out / "bucket"
    out.mkdir(parents=True)
    manifests.mkdir()
    for tool, raw in keep.items():
        (manifests / f"{tool}.json").write_bytes(raw)

    def emit(tool, version, description, files, **extra):
        name = f"{tool}-{version}-windows-x64.zip"
        asset = out / "assets" / name
        delivery.write_zip(asset, sorted(files.items()))
        sha = pkg.sha(asset.read_bytes())
        url = f"{RELEASES}{date}/{name}"
        manifest = {"version": version, "description": description,
                    "homepage": f"https://github.com/{config['repo']}", "license": config["license"],
                    "architecture": {"64bit": {"url": url, "hash": sha}}, **extra}
        (manifests / f"{tool}.json").write_bytes(pkg.encoded(manifest) + b"\n")

    for row in tools:
        tool, version = row["tool"], row["version"]
        if tool in keep:
            continue
        files = _files(payload, row)
        dependencies = pkg.loads(files[f"materials/{tool}/dependencies.json"])
        extra = {}
        if any(re.fullmatch(r"(?:msvcp|vcruntime|concrt)140(?:_\w+)?\.dll", dep["library"], re.I)
               for dep in dependencies.get("imports", [])):
            extra["suggest"] = {"vcredist": "extras/vcredist2022"}
        emit(tool, version, config["descriptions"][tool], files, bin=f"bin\\{tool}.exe", **extra)

    # 元包不拥有 shim，单品与套装可按任意顺序安装。
    if "xutils-all" in keep:
        return
    names = sorted(versions)
    note = "卸载 xutils-all 会保留各工具。升级与卸载请分别指定所需工具。"
    emit("xutils-all", date, f"xutils 的 {len(names)} 个命令行工具",
         {"LICENSE": (payload / "LICENSE").read_bytes(),
          "README.zh-CN.md": (note + "\n\n" + "\n".join(names) + "\n").encode()},
         depends=[f"xutils/{name}" for name in names], notes=note)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--payload", type=Path, required=True, help="已校验并解压的 Windows 正式套件")
    parser.add_argument("--date", required=True, help="套件版本，年.月.日")
    parser.add_argument("--out", type=Path, required=True, help="新输出目录")
    parser.add_argument("--bucket", type=Path, help="已发布清单所在的 bucket 目录，首发省略")
    args = parser.parse_args()
    try:
        generate(args.payload, args.out, delivery.configuration(args.date), args.bucket)
    except (OSError, ValueError, KeyError, TypeError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
