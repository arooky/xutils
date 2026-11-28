"""按明确实物/许可输入创建60独立包、历史验收包及脱仓消费索引。"""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import shutil
import sys

sys.dont_write_bytecode=True
spec=importlib.util.spec_from_file_location('package',Path(__file__).with_name('release-package.py'))
p=importlib.util.module_from_spec(spec);spec.loader.exec_module(p)


def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--inputs',type=Path,required=True)
    parser.add_argument('--materials',type=Path,required=True)
    parser.add_argument('--license',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    a=parser.parse_args();inputs=read(a.inputs)
    if len(inputs['artifacts'])!=60 or len({(r['tool'],r['platform']) for r in inputs['artifacts']})!=60:
        raise ValueError('必须恰好60份当前实物')
    a.output.mkdir(exist_ok=False)
    (a.output/'packages').mkdir();(a.output/'historical-upgrade-fixtures').mkdir()
    index=[]
    for historic,rows in ((False,inputs['artifacts']),(True,inputs.get('historical',[]))):
        for row in rows:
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
                dependencies['declaredSupportBaseline']='本批仅承诺Ubuntu 26.04 x86_64、glibc2.43、WSL2 Linux6.18.58.1实测环境；其他发行版/旧内核未认证。所列ELF ABI仅为必要下限'
            guide=f'''# {row['tool']} {row['version']} / {row['platform']}

本包保留原发布可执行文件字节。实际源码提交 `{row['sourceCommit']}`，产品标签 `{row['tag']}`。包内 manifest.json 覆盖所有有效载荷 SHA-256；可信索引另列整个 ZIP 的 SHA-256。校验和检测损坏与篡改，不构成发布者签名认证，请通过可信渠道获得索引和校验脚本。

{dependencies['declaredSupportBaseline']}。完整导入库、符号、系统库与第三方依赖见 dependencies.json。Go/C++原生程序、.NET NativeAOT均不需要安装.NET托管运行时；有动态依赖的包仍须满足系统库前提。Windows Watchfile 附原OpenSSL DLL；VC运行库由用户按官方来源预装，本包不会安装或替换系统组件。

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
            index.append(dict(tool=row['tool'],version=row['version'],platform=row['platform'],
                              package=relative,sha256=digest,artifactSha256=row['artifactSha256'],
                              sourceCommit=row['sourceCommit'],tag=row['tag'],tagCommit=row['tagCommit'],historical=historic))
    shutil.copyfile(Path(__file__).with_name('release-package.py'),a.output/'release-package.py')
    shutil.copyfile(a.license,a.output/'LICENSE')
    shutil.copyfile(Path(__file__).with_name('consume-distribution.py'),a.output/'consume-distribution.py')
    (a.output/'README.zh-CN.md').write_text('''# xutils Windows x64 / Linux x64 离线分发包

packages/ 为30工具两平台共60独立包；historical-upgrade-fixtures/ 为三栈6份真实旧版验收夹具（Whichx0.6.5、Retryx0.3.1、Proctree0.5.2），不是推荐的新安装版本。index.json 绑定每包版本、平台、实际buildSHA、产品标签、包hash和原实物hash。SHA256SUMS 可在可信渠道核对，校验和不是发布者签名。

使用 Python3.11或更新版本，无需pip依赖。从可信来源取得本目录后，先核对 index.json / SHA256SUMS 与 release-package.py 的hash。独立包可直接搬运并使用系统ZIP解压；每包附许可、依赖/系统前提和中文使用说明。

示例（先将尖括号替换为索引和任务目录中的真实值；Windows用python，Linux通常python3）：

```
python release-package.py verify packages/whichx-0.7.0-win-x64.zip --tool whichx --version 0.7.0 --sha256 <索引包hash>
python release-package.py init --root <全新私有目录绝对路径>
python release-package.py install packages/whichx-0.7.0-win-x64.zip --root <私有目录绝对路径> --tool whichx --version 0.7.0 --sha256 <索引包hash>
python release-package.py status --root <私有目录绝对路径> --tool whichx
python release-package.py rollback --root <私有目录绝对路径> --tool whichx
```

status返回已校验的实际executable路径，用户自行按绝对路径运行 --version / --help。首次安装没有previous，rollback会拒绝；升级须同工具更高版本，保留独立发布目录后原子切换状态；回退只切换已验证的previous。安装器不运行载荷、不改持久PATH、不修改系统组件。系统库存在性/ELF ABI预检只给出必要条件，不能认证所有旧系统。精确支持基线和动态依赖见各包 dependencies.json：本批只对Windows11 x64 build26300及Ubuntu26.04/WSL2 Linux6.18.58.1/glibc2.43实测环境承诺验收；VC依赖工具按14.51.36247.0基线预装，其他旧环境未认证。Encx Windows附LGPL源码/补丁和原对象重链材料。

完整脱仓验收入口：`python consume-distribution.py --bundle <本目录绝对路径> --work <全新验收目录绝对路径> --output <报告绝对路径>`。它复制本目录到私有目录，验证66包，仅执行本平台30工具的version/help/固定安全JSON，三栈代表真实跨版升级/回退及失败保护。不会把30工具幂等/拒绝事务测试冒称30工具各自跨版。测试会保留私有安装与双流报告供核对。请只在任务私有位置使用；Windows与Linux分别运行。

原实物与必要对象保留编译器嵌入工程诊断/PDB路径；公开文本没有本机详细日志或凭据，不声称二进制已去调试路径。许可证见项目LICENSE，各包第三方材料独立。
''',encoding='utf-8')
    document=dict(format=1,artifacts=index,verifierSha256=p.sha((a.output/'release-package.py').read_bytes()),
                  authentication='校验和不是签名，请从可信渠道取得本索引与脚本',
                  currentPackages=60,historicalFixtures=len(inputs.get('historical',[])))
    document['companions']={n:p.sha((a.output/n).read_bytes()) for n in ('release-package.py','consume-distribution.py','README.zh-CN.md','LICENSE')}
    (a.output/'index.json').write_bytes(p.encoded(document))
    (a.output/'SHA256SUMS').write_text('\n'.join([*(x['sha256']+'  '+x['package'] for x in index),
          *(value+'  '+name for name,value in document['companions'].items()),p.sha((a.output/'index.json').read_bytes())+'  index.json'])+'\n',encoding='utf-8')
    print(json.dumps(dict(currentPackages=60,historicalFixtures=document['historicalFixtures'],indexSha256=p.sha((a.output/'index.json').read_bytes()))))


if __name__=='__main__':main()
