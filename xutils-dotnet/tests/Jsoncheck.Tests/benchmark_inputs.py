"""生成等价回归与外部基准共用的可复现夹具，目录必须为新目录。"""
import argparse
import json
from pathlib import Path


def generate(folder):
    folder.mkdir(parents=True, exist_ok=False)
    cases = []
    # 4KiB 一条，数组末尾用空格补齐，精确到字节。含多字节、转义、数组和对象。
    prefix = '{"键":[0,true,null,"\\u0061"],"value":"'.encode()
    unit = prefix + b'x' * (4096 - len(prefix) - 3) + b'"}'
    for mib in (10, 100):
        target = folder / f'array-{mib}.json'
        count = mib * 256 - 1
        with target.open('wb') as stream:
            stream.write(b'[')
            for _ in range(count - 1):
                stream.write(unit + b',')
            stream.write(unit + b']')
            stream.write(b' ' * (mib * 1024**2 - stream.tell()))
        assert target.stat().st_size == mib * 1024**2
        cases.append(dict(name=f'校验{mib}MiB', argv=['--json', target.name], expected=dict(
            root_kind='array', element_count=count, bytes=target.stat().st_size, depth=4)))

    target = folder / 'wide.json'
    target.write_text(json.dumps({'api': {'data': {f'k{i}': i for i in range(100000)}}},
                                 separators=(',', ':')), encoding='utf-8')
    for count in (1, 128):
        args = ['--json', target.name]
        for i in range(count):
            args.extend(['--assert', f'number:/api/data/k{99999-i}'])
        cases.append(dict(name=f'十万属性{count}条断言', argv=args, assertions=count,
                          expected=dict(root_kind='object', property_count=1, depth=4)))
    (folder / 'cases.json').write_text(json.dumps(cases, indent=2, ensure_ascii=False), encoding='utf-8')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path)
    generate(parser.parse_args().folder)
