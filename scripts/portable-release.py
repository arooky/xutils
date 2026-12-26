"""从可信的完整离线分发包创建两个便携 ZIP，不执行包中代码。"""
import argparse
import hashlib
import importlib.util
from pathlib import Path
import re
import stat
import sys
import tempfile
import zipfile


def local_script(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


package = local_script('release-package')
binary = local_script('binary-dependencies')
TOOLS = local_script('version-index').TOOLS
readme = local_script('check-portable').readme
PRIVATE = re.compile(r'(?<!\w)[a-z]:[\\/]|\\\\|file:/+|/(?:home|Users|mnt|root|tmp|private|var/tmp)/|'
                     r'\.git/xutils-workflow/|\.codex[\\/]', re.I)
SECRET_KEYS = {"token", "password", "passwd", "secret", "apikey", "api_key",
               "api-key", "access_token", "access-token", "refresh_token", "refresh-token",
               "authorization", "client_secret", "client-secret"}
SECRET_PATTERN = re.compile(
    r"-----BEGIN (?:[A-Z0-9 ]+ )?PRIVATE KEY-----|\bBearer\s+\S+|"
    r"\b(?:gh[pousr]_[A-Za-z0-9_]{16,}|github_pat_[A-Za-z0-9_]{16,}|"
    r"AKIA[A-Z0-9]{16}|sk-[A-Za-z0-9_-]{16,})|"
    r"\b(?:token|password|passwd|secret|api[_-]?key|authorization|client[_-]?secret)"
    r"\s*[:=]\s*[\"']?[^\s\"',;}]+|https?://[^/\s:@]+:[^/\s@]+@", re.I)


def secret_values(value):
    result = []
    if isinstance(value, dict):
        for key, item in value.items():
            if key.lower() in SECRET_KEYS and item not in (None, "", False, [], {}):
                # 非字符串字段也属于敏感字段；嵌套值不能绕过 JSON 检查。
                result.append(str(item))
            result.extend(secret_values(item))
    elif isinstance(value, list):
        for item in value:
            result.extend(secret_values(item))
    return result


def public_text(name, data):
    text = data.decode('utf-8-sig')
    if name.endswith('.json'):
        # 展开 JSON 转义，避免路径和敏感键藏在 Unicode 转义里。
        value = package.loads(data)
        if secret_values(value):
            raise ValueError('公开清单含敏感字段')
        text = package.encoded(value).decode()
    # Markdown 里单独展示的反斜杠转义符不含主机名，完整 UNC 路径仍须拦截。
    paths = text.replace(r'`\\`', ' ') if name.endswith('.md') else text
    if not text.strip() or '\0' in text or PRIVATE.search(paths) or SECRET_PATTERN.search(text):
        raise ValueError('公开材料为空或含私有路径、疑似凭据')


def check_licenses(meta, payload, license_data):
    if payload['LICENSE'].splitlines() != license_data.splitlines():
        raise ValueError('项目许可与可信许可不符')
    records = package.loads(payload['third-party.json'])
    dependencies = package.loads(payload['dependencies.json'])
    by_component = {r['component']: r['version'] for r in records}
    if not records or len(by_component) != len(records) or any(
            not all(isinstance(r.get(k), str) and r[k].strip() for k in ('component', 'version', 'source'))
            for r in records):
        raise ValueError('第三方许可或来源缺失、重复')
    # 两种打包流程的 C++ 组件字段分别为 name 和 component。
    for item in dependencies.get('components', []) + dependencies.get('modules', []):
        name = item.get('name') or item.get('component') or item.get('module')
        if not name or by_component.get(name) != item['version']:
            raise ValueError('依赖缺少对应版本许可')
    if dependencies.get('stack') == 'go' and 'go' not in by_component:
        raise ValueError('缺少 Go 许可')
    if dependencies.get('stack') == 'dotnet-nativeaot':
        runtime = [k for k in by_component if k.startswith('dotnet-runtime')]
        if (len(runtime) < 2 or 'System.CommandLine' not in by_component or
                meta['tool'] == 'kvx' and 'YamlDotNet' not in by_component):
            raise ValueError('缺少 NativeAOT 相关许可')
    for name, component in package.CPP_DLL.get(meta['tool'], {}).items():
        if name in payload and component not in by_component:
            raise ValueError('随附 DLL 缺少第三方许可')


def verified_inputs(bundle):
    for name in ('index.json', 'SHA256SUMS'):
        package.no_links(bundle/name)
    raw = (bundle/'index.json').read_bytes()
    index = package.loads(raw)
    if index['format'] != 1 or 'LICENSE' not in index['companions']:
        raise ValueError('索引格式错误或缺少项目许可')
    for name in index['companions']:
        package.no_links(bundle/package.safe_name(name))
    verified = package.verify_bundle(bundle)
    if verified != index or raw != (bundle/'index.json').read_bytes():
        raise ValueError('校验期间索引已改变')
    rows = {}
    for row in index['artifacts']:
        if row['historical']:
            continue
        tool, version, platform = row['tool'], row['version'], row['platform']
        if row['package'] != f'packages/{tool}-{version}-{platform}.zip' or (tool, platform) in rows:
            raise ValueError('当前包路径不规范或身份重复')
        rows[tool, platform] = row
    if set(rows) != {(tool, platform) for tool in TOOLS for platform in package.PLATFORMS}:
        raise ValueError('当前包必须完整覆盖 30 个工具和两个目标平台')
    if any(rows[tool, 'win-x64']['version'] != rows[tool, 'linux-x64']['version'] for tool in TOOLS):
        raise ValueError('两平台版本不一致')
    license_data = (bundle/'LICENSE').read_bytes()
    if (package.sha(license_data) != index['companions']['LICENSE'] or
            license_data.splitlines() != (Path(__file__).resolve().parents[1]/'LICENSE').read_bytes().splitlines()):
        raise ValueError('分发包项目许可与仓库不符')
    return rows, package.sha(raw), license_data


def write_platform(target, platform, bundle, rows, index_sha, license_data):
    versions = []
    written = {}
    with zipfile.ZipFile(target, 'x') as archive:
        def add(name, data, executable=False):
            key = package.safe_name(name).casefold()
            digest = package.sha(data)
            if key in written:
                if name.endswith('.dll') and written[key] == (name, digest):
                    return
                raise ValueError('便携包同名文件冲突')
            written[key] = name, digest
            info = zipfile.ZipInfo(name)
            info.create_system = 3
            info.external_attr = (stat.S_IFREG | (0o755 if executable else 0o644)) << 16
            archive.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED)

        add('README.zh-CN.md', readme(platform))
        add('LICENSE', license_data)
        for tool in sorted(TOOLS):
            row = rows[tool, platform]
            meta, payload, digest = package.read_package(
                bundle/row['package'], expected_tool=tool, expected_version=row['version'],
                expected_platform=platform, expected_hash=row['sha256'])
            check_licenses(meta, payload, license_data)
            if platform == 'linux-x64':
                binary.check_ubuntu_2404(tool, package.loads(payload['dependencies.json'])['symbolVersions'])
            exe = 'bin/' + meta['executable']
            add(exe, payload[meta['executable']], executable=True)
            for name in sorted(payload):
                if name.endswith('.dll'):
                    add('bin/' + name, payload[name])
                elif name.startswith(('licenses/', 'relink/')) or name in ('dependencies.json', 'third-party.json'):
                    if name.endswith(('.txt', '.md', '.json', '.py')):
                        public_text(name, payload[name])
                    add(f'materials/{tool}/{name}', payload[name])
            versions.append(dict(tool=tool, version=meta['version'], sourceCommit=meta['sourceCommit'],
                                 tag=meta['tag'], tagCommit=meta['tagCommit'], releaseKind=meta.get('releaseKind'),
                                 artifactSha256=meta['artifactSha256'], packageSha256=digest, executable=exe))
        add('versions.json', package.encoded(dict(format=1, platform=platform, indexSha256=index_sha, tools=versions)))


def build(bundle, output):
    bundle, output = package.no_links(bundle), package.no_links(output)
    if output.exists() or output.is_relative_to(bundle):
        raise ValueError('须指定完整包之外的新目录')
    inputs = verified_inputs(bundle)
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as temporary:
        stage = Path(temporary)/'portable'
        stage.mkdir()
        sums = []
        for platform in sorted(package.PLATFORMS):
            target = stage/f'xutils-portable-{platform}.zip'
            write_platform(target, platform, bundle, *inputs)
            with target.open('rb') as stream:
                sums.append(hashlib.file_digest(stream, 'sha256').hexdigest() + '  ' + target.name + '\n')
        (stage/'SHA256SUMS').write_bytes(''.join(sums).encode())
        stage.rename(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True, help='可信的完整离线包目录')
    parser.add_argument('--output', type=Path, required=True, help='尚不存在的输出目录')
    args = parser.parse_args()
    try:
        build(args.bundle, args.output)
    except (OSError, ValueError, TypeError, KeyError, AttributeError, IndexError, zipfile.BadZipFile) as error:
        print('便携包生成失败，请检查输入完整性、许可、公开材料及输出位置。', type(error).__name__, file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
