"""只读比较源码、平台分发与已有安装快照。默认比较源码与工作树中的平台 TSV。"""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
import zipfile

sys.dont_write_bytecode = True
SCRIPTS = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('package_index', SCRIPTS/'package-index.py')
index = importlib.util.module_from_spec(spec)
spec.loader.exec_module(index)
versions = index.local_script('version-index')
installed = index.local_script('installed-status')
package = index.package
PLATFORMS = {'linux-x64': 'linux', 'win-x64': 'windows'}
MEASURED = {'version-drift', 'matches-source-version'}
UNAVAILABLE = {'not-on-external-path', 'not-native-skipped', 'changed-during-probe',
               'probe-timeout', 'invalid-version-response', 'cannot-read-or-run'}


def rows_by_tool(data, commit_field):
    if (type(data['schemaVersion']) is not int or data['schemaVersion'] != 1
            or not re.fullmatch('[a-f0-9]{40}', data[commit_field])
            or not isinstance(data['tools'], list)):
        raise ValueError('快照头无效')
    rows = {}
    for row in data['tools']:
        name = row['tool']
        if not re.fullmatch('[a-z][a-z0-9]{1,30}', name) or name in rows:
            raise ValueError('无效或重复的工具名')
        rows[name] = row
    return rows


def source_rows(data):
    rows = rows_by_tool(data, 'commit')
    if (not rows or data['scope'] not in ('source', 'full')
            or data['ok'] is not True or data['issues'] != []):
        raise ValueError('需要完整且通过检查的版本索引')
    for row in rows.values():
        if row['sourceIssues'] != [] or not re.fullmatch(package.SEMVER, row['effectiveVersion']):
            raise ValueError('源码版本有误')
    return rows


def recorded_rows(data, platform):
    rows = rows_by_tool(data, 'sourceCommit')
    if data['platform'] != PLATFORMS[platform]:
        raise ValueError('安装快照平台不符')
    for tool, row in rows.items():
        status = row['status']
        if status in UNAVAILABLE:
            continue  # 探测时文件已变化等情况即使有 actualVersion 也不可用
        if (status not in MEASURED or not re.fullmatch(package.SEMVER, row['expectedVersion'])
                or not re.fullmatch('[a-f0-9]{64}', row['sha256'])
                or not isinstance(row['actualVersion'], str)
                or type(row['versionProbe']['exitCode']) is not int
                or row['versionProbe'].get('timedOut', False) is not False
                or installed.version(row['versionProbe'], tool) != row['actualVersion']
                or (row['expectedVersion'] == row['actualVersion']) != (status == 'matches-source-version')):
            raise ValueError('安装实测结果不一致')
    return rows


def distribution(args):
    if args.bundle:
        return 'bundle', index.bundle_rows(args.bundle.absolute(), args.platform)
    tsv = args.index or SCRIPTS/(args.platform + '.tsv')
    return 'tsv', {name: dict(version=version, sha256=digest)
                   for name, (version, digest, _) in index.read_index(tsv, args.platform).items()}


def compare(args):
    source = (package.loads(args.inventory.read_bytes()) if args.inventory else
              versions.audit(SCRIPTS.parent, args.ref or 'HEAD', scope='source'))
    sources = source_rows(source)
    kind, packages = distribution(args)
    snapshot = package.loads(args.installed.read_bytes()) if args.installed else None
    records = recorded_rows(snapshot, args.platform) if args.installed else {}
    results = []
    tools = sources.keys() | packages.keys()
    if args.tool and not set(args.tool) <= tools:
        raise argparse.ArgumentError(None, '指定工具在源码和分发中均不存在')
    for tool in sorted(set(args.tool) if args.tool else tools):
        src = sources[tool]['effectiveVersion'] if tool in sources else None
        dist = packages.get(tool, {})
        row = records.get(tool, {})
        status = row.get('status', 'missing-record' if snapshot else 'not-requested')
        actual = row['actualVersion'] if status in MEASURED else None
        digest = row['sha256'] if actual else None
        artifact = dist.get('artifactSha256')
        issues = []
        if src is None:
            issues.append('source-missing')
        elif not dist:
            issues.append('distribution-missing')
        elif src != dist['version']:
            issues.append('source-distribution-version')
        if snapshot and not actual:
            issues.append('installation-unavailable')
        if actual and src and actual != src:
            issues.append('source-installation-version')
        if actual and dist and actual != dist['version']:
            issues.append('distribution-installation-version')
        if digest and artifact and digest != artifact:
            issues.append('distribution-installation-hash')
        results.append(dict(tool=tool, sourceVersion=src, distributionVersion=dist.get('version'),
                            packageSha256=dist.get('sha256'), artifactSha256=artifact, installedVersion=actual,
                            installedSha256=digest, recordedStatus=status, differences=issues))
    count = sum(bool(row['differences']) for row in results)
    return dict(schemaVersion=1, sourceCommit=source['commit'], platform=args.platform,
                distribution=kind, installationSourceCommit=snapshot['sourceCommit'] if snapshot else None,
                tools=results, differentTools=count, ok=count == 0)


def display(report):
    print(f"源码 {report['sourceCommit']}  分发 {report['platform']} ({report['distribution']})  "
          f"安装快照基准 {report['installationSourceCommit'] or '未提供'}")
    print('工具\t源码\t分发\t安装\t原探测状态\t差异')
    for row in report['tools']:
        print(row['tool'], row['sourceVersion'] or '-', row['distributionVersion'] or '-', row['installedVersion'] or '-',
              row['recordedStatus'], ','.join(row['differences']) or '-', sep='\t')
    print(f"共 {len(report['tools'])} 款，差异或缺证据 {report['differentTools']} 款")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    src = parser.add_mutually_exclusive_group()
    src.add_argument('--inventory', type=Path, help='已通过的 version-index.py JSON，跳过 Git')
    src.add_argument('--ref', help='源码提交，默认 HEAD')
    dist = parser.add_mutually_exclusive_group()
    dist.add_argument('--index', type=Path, help='平台 TSV，默认取本脚本同目录')
    dist.add_argument('--bundle', type=Path, help='完整离线分发目录，校验实物并只比较当前包')
    parser.add_argument('--installed', type=Path, help='已有 installed-status.py JSON，不启动探测')
    parser.add_argument('--platform', choices=sorted(PLATFORMS), default=package.SYSTEM, help='默认本机平台')
    parser.add_argument('--tool', action='append', help='只比较指定工具，可重复')
    parser.add_argument('--json', action='store_true', help='输出 JSON')
    args = parser.parse_args()
    try:
        report = compare(args)
    except argparse.ArgumentError as error:
        parser.error(str(error))
    except FileNotFoundError:
        print('找不到输入文件、分发成员或 Git。', file=sys.stderr)
        return 4
    except PermissionError:
        print('没有读取权限。', file=sys.stderr)
        return 5
    except subprocess.TimeoutExpired:
        print('版本索引检查超时。', file=sys.stderr)
        return 124
    except (ValueError, KeyError, TypeError, AttributeError, IndexError, OSError, RuntimeError, zipfile.BadZipFile):
        print('源码检查失败或输入无效，请检查版本索引、平台分发及安装快照。', file=sys.stderr)
        return 3
    if args.json:
        print(json.dumps(report, ensure_ascii=False, indent=2))
    else:
        display(report)
    return 0 if report['ok'] else 1


if __name__ == '__main__':
    sys.exit(main())
