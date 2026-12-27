"""从 Git 提交核对各工具的版本声明，可另核本地附注标签及其来源。"""
import argparse
from datetime import datetime, timezone
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tomllib
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
GENERATOR = 'xutils-dotnet/Directory.Build.targets'
VERSION = r'(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?'


def git(repo, *args, data=None):
    result = subprocess.run(['git', '--no-optional-locks', '-C', str(repo), *args], input=data,
                            env=dict(os.environ, GIT_NO_LAZY_FETCH='1'), capture_output=True, timeout=30)
    if result.returncode:
        raise RuntimeError(result.stderr.decode('utf-8', 'replace').strip())
    return result.stdout


def blobs(repo, paths):
    """按提交散列批量读取原文，不检出文件，也不运行构建脚本。"""
    paths = list(paths)
    if not paths:
        return {}
    stream = io.BytesIO(git(repo, 'cat-file', '--batch', data=''.join(p + '\n' for p in paths).encode()))
    files = {}
    for path in paths:
        header = stream.readline().split()
        if header[-1:] == [b'missing']:
            continue
        if len(header) != 3 or header[1] != b'blob':
            raise ValueError(f'无法读取版本文件 {path}')
        files[path] = stream.read(int(header[2])).decode('utf-8-sig')
        if stream.read(1) != b'\n':
            raise ValueError(f'文件不完整 {path}')
    return files


def paths_for(tool, projects):
    for path in projects:
        if Path(path).stem.lower() == tool:
            yield 'dotnet', path
    subdir = '' if tool == 'sizex' else tool + '/'
    yield 'go', f'xutils-go/internal/{subdir}core/report.go'
    yield 'cpp', f'xutils-cpp/apps/{tool}/CMakeLists.txt'


def property_value(project, name):
    values = [node.text for group in project.findall('PropertyGroup') for node in group.findall(name)
              if 'Condition' not in group.attrib and 'Condition' not in node.attrib]
    return values[0] if len(values) == len(project.findall('PropertyGroup/' + name)) == 1 else None


def without_comments(text):
    return re.sub(r'(?s:/\*.*?\*/)|//[^\n]*', ' ', text)


def go_string_values(text, name):
    """按声明保留每次赋值，非字面量也占一项，避免漏报重复。"""
    pattern = rf'(?m)^\s*(?:const\s+)?{re.escape(name)}(?:\s+string)?\s*=\s*([^\r\n]+)'
    values = []
    for declaration in re.findall(pattern, without_comments(text)):
        literal = re.fullmatch(r'"([^"]+)"[ \t]*;?[ \t]*', declaration)
        values.append(literal[1] if literal else None)
    return values


def extract(tool, stack, text, issues):
    if stack == 'dotnet':
        try:
            values = [property_value(ET.fromstring(text), 'Version')]
        except ET.ParseError:
            values = []
    elif stack == 'go':
        values = go_string_values(text, 'Version')
    else:
        macro = tool.upper() + '_VERSION'
        cmake = re.sub(r'#[^\n]*', '', text)
        values = re.findall(rf'\bset\(\s*{macro}_VALUE\s+"([^"]+)"\s*\)', cmake)
        injected = re.findall(rf'\btarget_compile_definitions\([^)]*\b{macro}="([^"]+)"', cmake)
        if injected != ['${' + macro + '_VALUE}']:
            issues.append('未核实 CMake 版本宏的实际注入关系')
            values = []
    if len(values) > 1:
        issues.append('版本声明重复')
    if not values or not re.fullmatch(VERSION, values[0] or ''):
        issues.append('无法确定构建版本')
        return None
    return values[0]


def source_version(tool, root=ROOT):
    """读取工作树中的主构建声明，供构建和打包共用。"""
    if tool not in TOOLS:
        raise ValueError(f'未知工具 {tool}')
    root = Path(root)
    projects = (p.relative_to(root).as_posix() for p in (root/'xutils-dotnet/src').glob('*/*.csproj'))
    inputs = [(stack, path) for stack, path in paths_for(tool, projects) if (root/path).is_file()]
    if len(inputs) != 1:
        raise ValueError(f'{tool} 应有且仅有一个构建来源')
    stack, path = inputs[0]
    issues = []
    version = extract(tool, stack, (root/path).read_text(encoding='utf-8-sig'), issues)
    if issues:
        raise ValueError(f'{tool} {path} ' + '、'.join(issues))
    return version


def generated_constant(targets, version):
    """只认项目现有的生成模板、编译输入与校验关系，不执行 MSBuild。"""
    condition = "'$(XutilsGenerateToolVersion)' == 'true'"
    try:
        project = ET.fromstring(targets)
        generate, = project.findall("Target[@Name='GenerateXutilsToolVersion']")
        validate, = project.findall("Target[@Name='ValidateXutilsToolVersion']")
        writer, = generate.findall('WriteLinesToFile')
        compiler, = generate.findall('ItemGroup/Compile')
        peek, = validate.findall('XmlPeek')
        return bool(version and re.fullmatch(property_value(project, '_XutilsSemVerPattern'), version)
                    and generate.get('Condition') == validate.get('Condition') == condition
                    and 'CoreCompile' in generate.get('BeforeTargets', '').split(';')
                    and 'ValidateXutilsToolVersion' in generate.get('DependsOnTargets', '').split(';')
                    and property_value(generate, '_XutilsToolVersionFile') == '$(IntermediateOutputPath)Xutils.ToolVersion.g.cs'
                    and writer.get('File') == compiler.get('Include') == '$(_XutilsToolVersionFile)'
                    and writer.get('Lines') == 'namespace XUtils.Build { internal static class ToolVersion { internal const string Value = "$(Version)"%3B } }'
                    and peek.get('XmlInputPath') == '$(MSBuildProjectFullPath)'
                    and peek.get('Query') == '/Project/PropertyGroup[not(@Condition)]/Version[not(@Condition)]/text()'
                    and {'XUTILS1101', 'XUTILS1102', 'XUTILS1103'} <= {e.get('Code') for e in validate.findall('Error')})
    except (ET.ParseError, ValueError, TypeError, re.error):
        return False


def embedded_versions(tool, stack, path, version, files, issues):
    if stack == 'cpp':
        name = f'xutils-cpp/apps/{tool}/src/version.hpp'
        pattern = rf'(?m)^[ \t]*#[ \t]*define[ \t]+{tool.upper()}_VERSION\b([^\n]*)'
        values = re.findall(pattern, without_comments(files.get(name, '')))
        if values:
            match = re.fullmatch(r'"([^"]+)"', values[0].strip()) if len(values) == 1 else None
            yield dict(path=name, role='fallback', version=match[1] if match else None)
    elif stack == 'dotnet':
        name = path.rsplit('/', 1)[0] + '/Output/JsonOut.cs'
        code = without_comments(files.get(name, ''))
        literals = re.findall(r'\bToolVersion\s*=\s*"([^"]+)"', code)
        references = re.findall(r'\bToolVersion\s*=\s*global::XUtils\.Build\.ToolVersion\.Value\s*;', code)
        try:
            enabled = property_value(ET.fromstring(files[path]), 'XutilsGenerateToolVersion') == 'true'
        except ET.ParseError:
            enabled = False
        if enabled or references:
            verified = enabled and len(references) == 1 and generated_constant(files.get(GENERATOR, ''), version)
            if not verified:
                issues.append('未核实 .NET 构建期版本常量的实际生成关系')
            yield dict(path=name, role='json', version=version if verified else None, derivation='build-constant',
                       derivedFrom=path, generator=GENERATOR, verified=verified)
            if literals:
                issues.append('已启用生成版本但 JSON 仍包含独立版本字面量')
                for value in literals:
                    yield dict(path=name, role='json-literal', version=value)
        else:
            # 历史产品标签中的 JSON 使用显式常量，仍需核对其真实值。
            yield dict(path=name, role='json', version=literals[0] if len(literals) == 1 else None)


def inspect_source(tool, files, projects):
    issues, sources = [], []
    design = f'docs/tools/{tool}.md'
    versions, invalid_version = set(), False
    for line in files.get(design, '').splitlines()[:10]:
        if not line.lstrip().startswith('>'):
            continue
        for field in re.split(r'[·|]', line.lstrip()[1:]):
            declaration = re.match(r'\s*(?:当前)?(版本(?:目标)?|状态)[：:][ \t]*(.*)', field)
            if not declaration:
                continue
            label, value = declaration.groups()
            # “设计中”等非版本状态不是声明；历史说明也不因包含“版本”二字成为输入。
            if label == '状态' and not re.match(r'v?\d', value):
                continue
            version_match = re.match(rf'v?({VERSION})(?![0-9A-Za-z.+-])', value)
            if version_match:
                versions.add(version_match[1])
            else:
                invalid_version = True
    design_version = next(iter(versions)) if len(versions) == 1 and not invalid_version else None
    if design_version is None:
        issues.append('设计头部状态与版本目标不一致' if versions else '无法提取设计版本')
    stack = path = version = None
    inputs = [(stack, path) for stack, path in paths_for(tool, projects) if path in files]
    if len(inputs) != 1:
        issues.append('应有且仅有一个构建来源')
    else:
        stack, path = inputs[0]
        version = extract(tool, stack, files[path], issues)
        role = {'dotnet': 'project', 'go': 'constant', 'cpp': 'cmake'}[stack]
        sources.append(dict(path=path, role=role, version=version))
        for source in embedded_versions(tool, stack, path, version, files, issues):
            sources.append(source)
            if source['version'] is None:
                issues.append(f"版本来源无法提取：{source['path']}")
            elif version and source['version'] != version:
                issues.append(f"版本来源不一致：{source['role']}={source['version']}，构建版本={version}")
        if version and design_version and version != design_version:
            issues.append('构建版本与设计版本不一致')
    return dict(tool=tool, stack=stack, effectiveVersion=version, effectiveSource=path, designPath=design,
                designVersion=design_version, versionSources=sources, sourceIssues=issues, issues=issues.copy())


def inspect_tags(repo, master, rows):
    refs = git(repo, 'for-each-ref', '--format=%(refname) %(objectname) %(objecttype) %(*objectname) %(*objecttype)', 'refs/tags')
    tags = {name: fields for name, *fields in (line.split() for line in refs.decode('utf-8', 'replace').splitlines())}
    merged = set(git(repo, 'for-each-ref', '--merged=' + master, '--format=%(objectname)', 'refs/tags').decode().splitlines())
    inputs = {}
    for row in rows:
        version = row['effectiveVersion']
        if not version:
            continue
        tag = row['tag'] = f"{row['tool']}-v{version}"
        fields = tags.get('refs/tags/' + tag)
        if not fields:
            row['issues'].append('本地目标标签不存在或无法读取')
        elif fields[1] != 'tag':
            row['issues'].append('本地目标标签不是附注标签')
        elif fields[3] != 'commit':
            row['issues'].append('标签未指向提交')
        else:
            row.update(tagCommit=fields[2], mergedIntoMaster=fields[0] in merged)
            if not row['mergedIntoMaster']:
                row['issues'].append('本地目标标签未合入 master')
            inputs[f"{row['tagCommit']}:{row['effectiveSource']}"] = row
    contents = blobs(repo, inputs)
    for path, row in inputs.items():
        issues = []
        number = extract(row['tool'], row['stack'], contents.get(path, ''), issues)
        row['tagSourceVersion'] = number
        if issues or number != row['effectiveVersion']:
            row['issues'].append('目标标签中的构建版本不一致')


def audit(repo, ref='HEAD', scope='full'):
    if scope not in ('source', 'full'):
        raise ValueError('未知版本索引范围')
    commit = git(repo, 'rev-parse', '--verify', '--end-of-options', ref + '^{commit}').decode().strip()
    files = git(repo, 'ls-tree', '-r', '-z', '--name-only', commit, '--', 'docs/tools', 'xutils-dotnet',
                'xutils-go/cmd', 'xutils-go/internal', 'xutils-cpp/apps', 'distribution.toml').decode('utf-8', 'replace').split('\0')
    projects = [p for p in files if re.fullmatch(r'xutils-dotnet/src/[A-Za-z0-9]+/[A-Za-z0-9]+\.csproj', p)]
    tools = {Path(p).stem for p in files if re.fullmatch(r'docs/tools/[a-z0-9]+\.md', p)}
    wanted = {GENERATOR, 'distribution.toml'}
    for tool in tools:
        wanted.update([f'docs/tools/{tool}.md', f'xutils-cpp/apps/{tool}/src/version.hpp'])
        wanted.update(path for _, path in paths_for(tool, projects))
    wanted.update(p.rsplit('/', 1)[0] + '/Output/JsonOut.cs' for p in projects)
    contents = blobs(repo, (commit + ':' + path for path in wanted.intersection(files)))
    sources = {name.split(':', 1)[1]: data for name, data in contents.items()}
    rows = [inspect_source(tool, sources, projects) for tool in sorted(tools)]
    master = None
    if scope == 'full':
        master = git(repo, 'rev-parse', '--verify', 'refs/heads/master^{commit}').decode().strip()
        inspect_tags(repo, master, rows)
    issues = [f"{row['tool']}：{issue}" for row in rows for issue in row['issues']]
    # 同一提交内比对设计、构建入口和登记，早于工具目录的版本仍可按实际入口核对。
    entries = {Path(p).stem.lower() for p in projects}
    entries.update(Path(p).parent.name for p in files if re.fullmatch(
        r'xutils-go/cmd/[^/]+/main\.go|xutils-cpp/apps/[^/]+/CMakeLists\.txt', p))
    groups = tomllib.loads(sources.get('distribution.toml', '')).get('tools')
    if groups is not None:
        expected = registered_tools(groups)
        if expected != entries:
            issues.append(f'工具集合不一致，登记与构建入口不同 {sorted(expected ^ entries)}')
    if not tools or tools != entries:
        issues.append(f'工具集合不一致，缺少设计 {sorted(entries - tools)}，多出 {sorted(tools - entries)}')
    return dict(schemaVersion=1, capturedAt=datetime.now(timezone.utc).isoformat(), commit=commit, masterCommit=master,
                scope=scope, checks=dict(sourceConsistency=True, localTagsAndMaster=scope == 'full'),
                fullIndexCertified=scope == 'full' and not issues, productDeliveryCertified=False,
                buildConstantSources=[dict(tool=row['tool'], source=s['path'], derivedFrom=s['derivedFrom'],
                                           generator=s['generator'], verified=s['verified'])
                                      for row in rows for s in row['versionSources'] if s.get('derivation') == 'build-constant'],
                tools=rows, issues=issues, ok=not issues)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', type=Path, default=Path('.'))
    parser.add_argument('--ref', default='HEAD')
    parser.add_argument('--scope', choices=('full', 'source'), default='full', help='默认同时核对本地标签，source 只核对版本声明')
    parser.add_argument('--output', type=Path, help='保存完整 JSON 到新文件，默认写入标准输出')
    args = parser.parse_args()
    try:
        report = audit(args.repo.resolve(), args.ref, args.scope)
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            with args.output.open('x', encoding='utf-8') as stream:
                json.dump(report, stream, ensure_ascii=False, indent=2)
            report = dict(ok=report['ok'], scope=report['scope'], commit=report['commit'],
                          tools=len(report['tools']), issues=report['issues'])
        sys.stdout.buffer.write((json.dumps(report, ensure_ascii=False) + '\n').encode('utf-8'))
        return 0 if report['ok'] else 1
    except (OSError, RuntimeError, ValueError, subprocess.TimeoutExpired) as error:
        sys.stderr.buffer.write(f'无法核对版本：{error}\n'.encode('utf-8'))
        return 1


def registered_tools(groups):
    if not isinstance(groups, dict) or not all(isinstance(group, dict) for group in groups.values()):
        raise ValueError('无效的工具登记')
    tools = frozenset(tool for group in groups.values() for tool in group)
    if not tools or len(tools) != sum(map(len, groups.values())):
        raise ValueError('工具登记为空或重复')
    return tools


if __name__ == '__main__':
    sys.exit(main())
else:
    # 导入方核对当前构建，命令行审计只读取指定 Git 提交。
    with (ROOT / 'distribution.toml').open('rb') as stream:
        TOOLS = registered_tools(tomllib.load(stream)['tools'])
