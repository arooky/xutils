"""按明确实物/许可输入创建60独立包、历史验收包及脱仓消费索引。"""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import runpy
import shutil
import sys

sys.dont_write_bytecode=True
spec=importlib.util.spec_from_file_location('package',Path(__file__).with_name('release-package.py'))
p=importlib.util.module_from_spec(spec);spec.loader.exec_module(p)
check_ubuntu_2404=runpy.run_path(str(Path(__file__).with_name('binary-dependencies.py')))['check_ubuntu_2404']


def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--inputs',type=Path,required=True)
    parser.add_argument('--materials',type=Path,required=True)
    parser.add_argument('--license',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--base-bundle',type=Path,help='复用已验证的旧bundle中身份完全相同的原包；差量旧包另保全供升级回退')
    a=parser.parse_args();inputs=read(a.inputs)
    base=p.verify_bundle(a.base_bundle) if a.base_bundle else None
    base_rows=base['artifacts'] if base else []
    reused=[];rebuilt=[];upgrade_pairs=[];retained_previous=[]
    if len(inputs['artifacts'])!=60 or len({(r['tool'],r['platform']) for r in inputs['artifacts']})!=60:
        raise ValueError('必须恰好60份当前实物')
    a.output.mkdir(exist_ok=False)
    (a.output/'packages').mkdir();(a.output/'historical-upgrade-fixtures').mkdir()
    index=[]
    for historic,rows in ((False,inputs['artifacts']),(True,inputs.get('historical',[]))):
        for row in rows:
            if row['platform']=='linux-x64':
                check_ubuntu_2404(row['tool'], row['dependencies']['symbolVersions'])
            keys=('tool','version','platform','sourceCommit','tag','tagCommit','artifactSha256')
            old=next((x for x in base_rows if x['historical']==historic and all(x[k]==row[k] for k in keys)),None)
            if old:
                # 身份与完整性已由verify_bundle核实，保留ZIP原字节，不调用build重建。
                raw=(a.base_bundle/old['package']).read_bytes()
                meta,payload=p.verify_bytes(raw,expected_hash=old['sha256'])
                if p.sha(Path(row['binary']).read_bytes())!=row['artifactSha256']:
                    raise ValueError('复用包对应原实物hash变化')
                if p.loads(payload['third-party.json'])!=row['thirdParty']:
                    raise ValueError('复用包第三方许可元数据变化')
                for item in row['thirdParty']:
                    if (a.materials/item['file']).read_bytes()!=payload[item['file']]:
                        raise ValueError('复用包许可原文字节变化')
                if payload['LICENSE']!=a.license.read_bytes():raise ValueError('复用包项目许可变化')
                recorded=p.loads(payload['dependencies.json'])
                for key in ('declaredSupportBaseline','vcRuntimeBaseline'):recorded.pop(key,None)
                if recorded!=row['dependencies']:raise ValueError('复用包依赖声明变化')
                proof=p.loads(payload['provenance.json'])
                if proof.get('sourceProof')!=row.get('sourceProof') or proof['embeddedBuildPaths']!=row['embeddedBuildPaths']:
                    raise ValueError('复用包来源声明变化')
                for name,path in row.get('extraFiles',{}).items():
                    if Path(path).read_bytes()!=payload.get(name):raise ValueError('复用包附加材料变化')
                target=a.output/old['package'];target.parent.mkdir(parents=True,exist_ok=True)
                target.write_bytes(raw);index.append(dict(old));reused.append(old['package']);continue
            binary=Path(row['binary']).read_bytes()
            if p.sha(binary)!=row['artifactSha256']:raise ValueError('原实物hash变化')
            meta={k:row[k] for k in ('tool','version','platform','sourceCommit','tag','tagCommit','artifactSha256')}
            meta.update(format=2,executable=row['tool']+('.exe' if row['platform']=='win-x64' else ''))
            provenance={k:meta[k] for k in ('tool','version','platform','sourceCommit','tag','tagCommit','artifactSha256')}
            provenance.update(sourceBinding='原实物来源绑定已验收；实际buildSHA与产品标签分别列出，不将标签SHA冒充buildSHA',
                              embeddedBuildPaths=row['embeddedBuildPaths'],historicalUpgradeFixture=historic)
            if 'sourceProof' in row:provenance['sourceProof']=row['sourceProof']
            dependencies=dict(row['dependencies'])
            if row['platform']=='win-x64':
                dependencies['declaredSupportBaseline']='本批仅承诺Windows 11 x64 build 26300实测环境；其他Windows版本未认证，请先自行隔离验证'
                if any(i['library'].lower().startswith(('msvcp140','vcruntime140')) for i in dependencies['imports']):
                    dependencies['vcRuntimeBaseline']='本批实测Microsoft VC v14 x64 Runtime 14.51.36247.0，要求不低于此基线；更旧runtime未认证'
            else:
                dependencies['declaredSupportBaseline']='Linux x64 按 Ubuntu 24.04 检查 ELF 符号要求，实际安装与运行结果以对应版本验收记录为准'
            guide=f'''# {row['tool']} {row['version']} / {row['platform']}

本包保留原发布可执行文件字节。实际源码提交 `{row['sourceCommit']}`，产品标签 `{row['tag']}`。包内 manifest.json 覆盖所有有效载荷 SHA-256；可信索引另列整个 ZIP 的 SHA-256。校验和检测损坏与篡改，不构成发布者签名认证，请通过可信渠道获得索引和校验脚本。

{dependencies['declaredSupportBaseline']}。完整导入库、符号、系统库与第三方依赖见 dependencies.json。Go/C++原生程序、.NET NativeAOT均不需要安装.NET托管运行时；有动态依赖的包仍须满足系统库前提。Windows 随包 DLL 见 dependencies.json 的 bundledRuntime，须保留在主程序同目录。VC运行库由用户按官方来源预装，本包不会安装或替换系统组件。

在独立目录解压后可直接运行 `./{meta['executable']} --version` 和 `./{meta['executable']} --help`。建议先用同渠道 release-package.py 和可信索引校验。需要可回退安装时，用 Python3.11或更新版本执行 `python release-package.py init --root <全新空私有目录绝对路径>`，再执行 `python release-package.py install <包绝对路径> --root <私有根绝对路径> --tool {row['tool']} --version {row['version']} --sha256 <可信索引中的包hash>`。`status --root <私有根> --tool {row['tool']}` 返回实际可执行路径，用户自行调用该绝对路径；安装不执行载荷、不修改PATH、不替换本机bin。

升级对同一私有根安装更高版本包；每版本保留独立目录，最后原子切换状态，兼容旧程序仍在运行的情况。`rollback --root <私有根> --tool {row['tool']}` 将状态切回已完整验证的previous；损坏的当前版本可以回退，previous损坏则拒绝。用户文件放根目录自己的文件或目录中，不改releases/state。失败保持旧current，可能保留未激活的完整新版本用于重试。只保留最近两个激活状态，未删除更早的发布目录；不声称任意历史版本都能一键回退。并发操作立即拒绝；进程异常退出若遗留.install.lock，先核对锁内PID确实不再运行且没有安装进程，再手工移走此私有锁；不按锁年龄自动抢占。

项目MIT许可见LICENSE；第三方许可及准确来源见third-party.json与licenses/。Encx Windows的relink/另含LGPL源码、补丁与重链接材料。原二进制/必要对象可能含编译器嵌入的工程诊断/PDB路径，本包未改写原实物，不承诺二进制零构建路径；公开清单与材料未附本机原日志或凭据。原始详细构建证据保留在维护者本机。
'''
            payload={meta['executable']:binary,'LICENSE':a.license.read_bytes(),
                     'README.zh-CN.md':guide.encode(),'provenance.json':p.encoded(provenance),
                     'dependencies.json':p.encoded(dependencies),'third-party.json':p.encoded(row['thirdParty'])}
            for item in row['thirdParty']:
                data=(a.materials/item['file']).read_bytes()
                if p.sha(data)!=item['sha256']:raise ValueError('许可材料hash变化')
                payload[item['file']]=data
            for name,path in row.get('extraFiles',{}).items():payload[name]=Path(path).read_bytes()
            for name,data in payload.items():
                if name.endswith(('.json','.md','.txt','.py')) and re.search(rb'(?:[A-Za-z]:[\\/](?:Projects|Users)[\\/]|/home/[a-zA-Z][^ /]*[\\/]|(?:ghp_|github_pat_)[a-zA-Z0-9_]{15,})',data):
                    raise ValueError('公开文本有本机路径或疑似凭据：'+name)
            directory='historical-upgrade-fixtures' if historic else 'packages'
            relative=f'{directory}/{row["tool"]}-{row["version"]}-{row["platform"]}.zip'
            digest=p.build(meta,payload,a.output/relative)
            rebuilt.append(relative)
            index.append(dict(tool=row['tool'],version=row['version'],platform=row['platform'],
                              package=relative,sha256=digest,artifactSha256=row['artifactSha256'],
                              sourceCommit=row['sourceCommit'],tag=row['tag'],tagCommit=row['tagCommit'],historical=historic))
            if base and not historic:
                previous=next((x for x in base_rows if not x['historical'] and x['tool']==row['tool'] and x['platform']==row['platform']),None)
                if previous:
                    if tuple(map(int,previous['version'].split('.')))>=tuple(map(int,row['version'].split('.'))):
                        raise ValueError('差量必须严格升级版本')
                    previous=dict(previous)
                    destination='previous-packages/'+Path(previous['package']).name
                    (a.output/destination).parent.mkdir(exist_ok=True)
                    shutil.copyfile(a.base_bundle/previous['package'],a.output/destination)
                    previous['package']=destination
                    upgrade_pairs.append(dict(tool=row['tool'],platform=row['platform'],previous=previous,current=relative))
    if base:
        # 前轮伴随旧包不是 current；逐件验证身份后保持原 ZIP 字节并继续纳入可信索引。
        new_previous={x['previous']['package']:x['previous'] for x in upgrade_pairs}
        for old in p.previous_packages(a.base_bundle,base):
            name=old['package']
            if name in new_previous:
                if old!=new_previous[name]:raise ValueError('继承前版路径身份冲突')
                continue
            target=a.output/name;target.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(a.base_bundle/name,target)
            retained_previous.append(dict(old))
    shutil.copyfile(Path(__file__).with_name('release-package.py'),a.output/'release-package.py')
    shutil.copyfile(a.license,a.output/'LICENSE')
    shutil.copyfile(Path(__file__).with_name('consume-distribution.py'),a.output/'consume-distribution.py')
    (a.output/'README.zh-CN.md').write_text('''# xutils Windows x64 / Linux x64 离线分发包

packages/ 为30工具两平台共60独立包；historical-upgrade-fixtures/ 为三栈6份真实旧版验收夹具（Whichx0.6.5、Retryx0.3.1、Proctree0.5.2），不是推荐的新安装版本。index.json 绑定每包版本、平台、实际buildSHA、产品标签、包hash和原实物hash。SHA256SUMS 可在可信渠道核对，校验和不是发布者签名。

使用 Python3.11或更新版本，无需pip依赖。从可信来源取得本目录后，先核对 index.json / SHA256SUMS 与 release-package.py 的hash。独立包可直接搬运并使用系统ZIP解压；每包附许可、依赖/系统前提和中文使用说明。

示例（先将尖括号替换为索引和任务目录中的真实值；Windows用python，Linux通常python3）：

```
python release-package.py setup --bundle . --tool whichx --root <私有目录绝对路径>
python release-package.py status --root <私有目录绝对路径> --tool whichx
python release-package.py rollback --root <私有目录绝对路径> --tool whichx
```

setup自动识别Windows/Linux x64，只选可信索引artifacts中historical=false且规范packages路径的唯一current，不排序猜最新、不安装历史/前版夹具。校验完整目录、包和必要依赖后，首次创建全新私有根；已有根必须是此前初始化的私有根。对同一根再次setup即可幂等安装或更新。低层verify/init/install命令仍兼容，可按明确版本/hash操作独立包。

setup/status返回已校验的实际executable路径，用户自行按绝对路径运行 --version / --help。首次安装没有previous，rollback会拒绝；升级须同工具更高版本，保留独立发布目录后原子切换状态；回退只切换已验证的previous。安装器不运行载荷、不改持久PATH、不修改系统组件。系统库存在性/ELF ABI预检只给出必要条件，不能认证所有旧系统。精确支持基线和动态依赖见各包 dependencies.json：Windows 11 x64 实测基线为 build 26300，VC 依赖工具按 14.51.36247.0 基线预装，其他旧环境未认证。Linux x64 检查 Ubuntu 24.04 的符号版本上限，仍须在目标系统试装。Encx Windows附LGPL源码/补丁和原对象重链材料。

完整脱仓验收入口：`python consume-distribution.py --bundle <本目录绝对路径> --manager <本目录绝对路径>/release-package.py --work <全新验收目录绝对路径> --output <报告绝对路径>`。它复制本目录到私有目录，验证当前包、既有历史夹具及有差量时全部前版包，执行本平台30工具的version/help/固定安全JSON；旧三栈代表与本批差量工具的真实跨版升级/回退及失败保护分别列出，不把30工具幂等/拒绝事务测试冒称全部30工具各自跨版。测试会保留私有安装与双流报告供核对。请只在任务私有位置使用；Windows与Linux分别运行。

原实物与必要对象保留编译器嵌入工程诊断/PDB路径；公开文本没有本机详细日志或凭据，不声称二进制已去调试路径。许可证见项目LICENSE，各包第三方材料独立。
''',encoding='utf-8')
    if base:
        with (a.output/'README.zh-CN.md').open('a',encoding='utf-8') as guide:
            guide.write('\n## 本批差量升级材料\n\n')
            guide.write(f'本批仅更新{len(rebuilt)}个当前包，另{len(reused)}个当前或既有历史包保留原ZIP字节。current仍为30工具两平台60包；既有三栈历史夹具6包单列。\n\n')
            guide.write(f'previous-packages/另保全本批{len(upgrade_pairs)}个真实前版包及继承的{len(retained_previous)}个前轮伴随包，身份和hash列于delta-upgrades.json并由统一索引覆盖；这些包不是推荐安装版本。消费脚本校验全部当前/历史/前版包，在本平台逐个执行本批差量工具的失败保护、旧EXE锁定（Windows）、升级、回退和用户文件保全。继承前版仅做完整校验，不冒称本批再次实跑其升级；原三栈代表仍单独验证，不将这些范围冒称全部30工具逐工具跨版。\n')
    document=dict(format=1,artifacts=index,verifierSha256=p.sha((a.output/'release-package.py').read_bytes()),
                  authentication='校验和不是签名，请从可信渠道取得本索引与脚本',
                  currentPackages=60,historicalFixtures=len(inputs.get('historical',[])))
    document['companions']={n:p.sha((a.output/n).read_bytes()) for n in ('release-package.py','consume-distribution.py','README.zh-CN.md','LICENSE')}
    if base:
        delta=dict(format=1,baseIndexSha256=p.sha((a.base_bundle/'index.json').read_bytes()),
                   rebuilt=rebuilt,reused=reused,upgrades=upgrade_pairs,
                   scope='只重建差量，其他当前包和原历史夹具保持ZIP原字节；previous包仅用于真实跨版验收')
        if retained_previous:delta['retainedPrevious']=retained_previous
        (a.output/'delta-upgrades.json').write_bytes(p.encoded(delta))
        document['companions']['delta-upgrades.json']=p.sha((a.output/'delta-upgrades.json').read_bytes())
        for pair in upgrade_pairs:document['companions'][pair['previous']['package']]=pair['previous']['sha256']
        for row in retained_previous:document['companions'][row['package']]=row['sha256']
        document['delta']=dict(rebuiltPackages=len(rebuilt),reusedPackages=len(reused),previousPackages=len(upgrade_pairs))
        if retained_previous:document['delta']['retainedPreviousPackages']=len(retained_previous)
    (a.output/'index.json').write_bytes(p.encoded(document))
    (a.output/'SHA256SUMS').write_text('\n'.join([*(x['sha256']+'  '+x['package'] for x in index),
          *(value+'  '+name for name,value in document['companions'].items()),p.sha((a.output/'index.json').read_bytes())+'  index.json'])+'\n',encoding='utf-8')
    print(json.dumps(dict(currentPackages=60,historicalFixtures=document['historicalFixtures'],indexSha256=p.sha((a.output/'index.json').read_bytes()))))


if __name__=='__main__':main()
