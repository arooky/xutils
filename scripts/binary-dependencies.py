"""只读解析实际 PE/ELF 的导入与 ABI；不执行被检查的实物。"""
import argparse
import json
import os
from pathlib import Path
import re
import struct
import subprocess


def pe(path):
    data = Path(path).read_bytes()
    u16 = lambda p: struct.unpack_from('<H', data, p)[0]
    u32 = lambda p: struct.unpack_from('<I', data, p)[0]
    p = u32(0x3c)
    if data[p:p+4] != b'PE\0\0' or u16(p+4) != 0x8664:
        raise ValueError('必须是 x64 PE')
    n, optional_size, opt = u16(p+6), u16(p+20), p+24
    if u16(opt) != 0x20b:
        raise ValueError('必须是 PE32+')
    sections = []
    for i in range(n):
        s = opt + optional_size + i*40
        sections.append((u32(s+12), max(u32(s+8), u32(s+16)), u32(s+20)))

    def offset(rva):
        for start, size, raw in sections:
            if start <= rva < start + size:
                return raw + rva-start
        raise ValueError('PE RVA 越界')

    def string(rva):
        o = offset(rva)
        end = data.index(b'\0', o)
        return data[o:end].decode('ascii')

    imports = []
    directory = opt+112
    for kind, idx, width in [('normal', 1, 20), ('delay', 13, 32)]:
        rva = u32(directory+idx*8)
        if not rva:
            continue
        at = offset(rva)
        while any(data[at:at+width]):
            if kind == 'normal':
                thunk, name = u32(at) or u32(at+16), u32(at+12)
            else:
                if u32(at) != 1:
                    raise ValueError('不支持 VA 形式延迟导入')
                name, thunk = u32(at+4), u32(at+16)
            symbols, th = [], offset(thunk)
            while True:
                value = struct.unpack_from('<Q', data, th)[0]
                if not value:
                    break
                symbols.append('#'+str(value & 0xffff) if value >> 63 else string(value+2))
                th += 8
            imports.append(dict(library=string(name), kind=kind, symbols=symbols))
            at += width
    return dict(format='PE32+', machine='x86_64', imports=imports,
                peOsVersion=f'{u16(opt+40)}.{u16(opt+42)}',
                peSubsystemVersion=f'{u16(opt+48)}.{u16(opt+50)}',
                caveat='PE 标头不是全部导入符号和运行时 API 的可用版本证明；没有据此声称老 Windows 通过。')


# Ubuntu 24.04 amd64，glibc 2.39 和 GCC 14.2 运行库。按数字分段比较。
UBUNTU_2404 = {'GLIBC': '2.39', 'GLIBCXX': '3.4.33', 'CXXABI': '1.3.15', 'GCC': '14.0.0'}


def check_ubuntu_2404(tool, versions):
    for symbol in versions:
        family, _, version = symbol.partition('_')
        limit = UBUNTU_2404[family]
        if tuple(map(int, version.split('.'))) > tuple(map(int, limit.split('.'))):
            raise ValueError(f'{tool} 要求 {symbol}，超过 Ubuntu 24.04 的 {family}_{limit}。'
                             '请在 Ubuntu 24.04 构建环境中重建程序和依赖，C++ 使用 GCC 13。')


def elf(path):
    commands = []
    outputs = []
    for flags in (['-h'], ['-d'], ['--version-info'], ['-l']):
        command = ['readelf', '-W', *flags, str(path)]
        r = subprocess.run(command, capture_output=True, text=True, check=True,
                           env=dict(os.environ, LC_ALL='C'), timeout=60)
        commands.append(dict(command=command, exitCode=r.returncode, stdout=r.stdout, stderr=r.stderr))
        outputs.append(r.stdout)
    header, dynamic, versions, program = outputs
    if 'Advanced Micro Devices X86-64' not in header:
        raise ValueError('必须是 x64 ELF')
    needed = re.findall(r'\(NEEDED\).*?\[(.*?)\]', dynamic)
    abi = sorted(set(re.findall(r'Name: ((?:GLIBC|GLIBCXX|CXXABI|GCC)_\d+(?:\.\d+)+)\b', versions)))
    return dict(format='ELF64', machine='x86_64', needed=needed, symbolVersions=abi,
                interpreter=re.findall(r'Requesting program interpreter: (.*?)\]', program),
                static=not needed, commands=commands,
                caveat='符号版本给出本实物 ABI 下限，不等于旧发行版已通过；系统库运行时加载项另列。')


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('binary', type=Path)
    a = p.parse_args()
    result = pe(a.binary) if a.binary.read_bytes()[:2] == b'MZ' else elf(a.binary)
    print(json.dumps(result, ensure_ascii=False, indent=2))
