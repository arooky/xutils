"""从固定仓库下载并校验草稿，或在审批后仅将同一草稿转为正式发行。"""
import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import tempfile

spec = importlib.util.spec_from_file_location('gate', Path(__file__).with_name('release-gate.py'))
gate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gate)
p = gate.p
ZIPS = tuple(f'xutils-portable-{platform}.zip' for platform in sorted(p.PLATFORMS))
NAMES = (*ZIPS, 'SHA256SUMS')


def api(endpoint, *, output=None, publish=False):
    command = ['gh', 'api', '--hostname', 'github.com', endpoint]
    if publish:
        command += ['--method', 'PATCH', '-F', 'draft=false', '-f', 'make_latest=true']
    if output:
        command += ['-H', 'Accept: application/octet-stream']
    result = subprocess.run(command, stdout=output or subprocess.PIPE,
                            stderr=subprocess.PIPE, timeout=180)
    if result.returncode:
        # 不转发 gh 错误正文或下载重定向中的临时签名。
        raise RuntimeError(f'GitHub API 请求失败，退出码 {result.returncode}')
    if not output:
        return p.loads(result.stdout)


def draft_assets(args, endpoint):
    release = api(endpoint)
    if (release.get('draft') is not True or type(release.get('id')) is not int
            or release['id'] != args.draft or release.get('tag_name') != args.tag
            or release.get('target_commitish') != args.sha):
        raise ValueError('草稿身份、标签或目标提交不符')
    assets = {}
    for item in release['assets']:
        name = item['name']
        if (name not in NAMES or name in assets or item.get('state') != 'uploaded'
                or type(item.get('id')) is not int or item['id'] <= 0
                or type(item.get('size')) is not int or not 0 < item['size'] <= 4*p.LIMIT
                or not re.fullmatch(r'sha256:[0-9a-f]{64}', item.get('digest') or '')):
            raise ValueError('草稿资产名称、状态、编号、大小或摘要异常')
        assets[name] = item
    if set(assets) != set(NAMES) or len({a['id'] for a in assets.values()}) != len(NAMES):
        raise ValueError('草稿须恰好包含三份独立资产')
    # 固定文件顺序、双空格和 LF，把每个远端摘要绑定到外部验收过的清单。
    sums = ''.join(assets[name]['digest'][7:] + '  ' + name + '\n' for name in ZIPS).encode()
    manifest = assets['SHA256SUMS']
    if (p.sha(sums) != args.sha256 or manifest['digest'] != 'sha256:' + args.sha256
            or manifest['size'] != len(sums)):
        raise ValueError('草稿摘要与固定的 SHA256SUMS 不符')
    return assets


def verify(directory, assets):
    if {path.name for path in directory.iterdir()} != set(NAMES):
        raise ValueError('本地目录须恰好包含两份 ZIP 和 SHA256SUMS')
    for name in NAMES:
        path = p.no_links(directory/name)
        if not path.is_file() or path.stat().st_size != assets[name]['size']:
            raise ValueError('本地资产类型或大小不符：' + name)
        with path.open('rb') as stream:
            digest = hashlib.file_digest(stream, 'sha256').hexdigest()
        if 'sha256:' + digest != assets[name]['digest']:
            raise ValueError('本地资产摘要不符：' + name)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['fetch', 'publish'])
    for name in ('repo', 'tag', 'sha', 'sha256'):
        parser.add_argument('--'+name, required=True)
    parser.add_argument('--draft', type=int, required=True)
    parser.add_argument('--portable', type=Path, required=True)
    args = parser.parse_args(argv)
    if (args.repo.lower() != 'arooky/xutils' or args.draft <= 0
            or not re.fullmatch('xutils-v'+p.SEMVER, args.tag)
            or not re.fullmatch('[0-9a-f]{40}', args.sha)
            or not re.fullmatch('[0-9a-f]{64}', args.sha256)):
        raise ValueError('仓库、草稿编号、整套标签、提交或清单摘要无效')
    base = f'repos/{args.repo}/releases'
    endpoint = f'{base}/{args.draft}'
    directory = p.no_links(args.portable)
    if args.action == 'fetch':
        if directory.exists():
            raise ValueError('下载目标须为新目录')
        assets = draft_assets(args, endpoint)
        directory.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=directory.parent) as temporary:
            stage = Path(temporary)/'portable'
            stage.mkdir()
            for name in NAMES:
                with (stage/name).open('xb') as output:
                    api(f"{base}/assets/{assets[name]['id']}", output=output)
            verify(stage, assets)
            stage.rename(directory)
    else:
        gate.remote_tag(args.repo, args.tag, args.sha, api)
        verify(directory, draft_assets(args, endpoint))
        result = api(endpoint, publish=True)
        if (result.get('id') != args.draft or result.get('draft') is not False
                or result.get('tag_name') != args.tag):
            raise RuntimeError('无法确认草稿已发布，请复核远端状态')
    print(json.dumps(dict(action=args.action, draft=args.draft, tag=args.tag, sha=args.sha, sha256=args.sha256)))


if __name__ == '__main__':
    main()
