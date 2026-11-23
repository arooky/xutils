"""第一阶段风险复现；仅写入新建的证据目录，不操作用户文件。
encx 用冲突临时文件与干净目录对照；diffline/logx 用有界合成输入测量 Windows 峰值工作集。
缺陷观察不是修复验收。规模数据是单机样本，不是与竞品的性能排名。
"""
import argparse
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
import os
from pathlib import Path
import subprocess
import time

class Memory(c.Structure):
    _fields_ = [('cb',w.DWORD),('faults',w.DWORD)] + [(n,c.c_size_t) for n in ['peak','working','pool_peak','pool','nonpool_peak','nonpool','pagefile','pagefile_peak']]

def digest(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()

def run(command):
    start=time.perf_counter()
    with subprocess.Popen(command,stdout=subprocess.PIPE,stderr=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW) as proc:
        try: stdout,stderr=proc.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            proc.kill();proc.communicate();raise
        memory=Memory();memory.cb=c.sizeof(memory)
        api=c.WinDLL('kernel32',use_last_error=True).K32GetProcessMemoryInfo
        api.argtypes=[w.HANDLE,c.POINTER(Memory),w.DWORD]
        if not api(int(proc._handle),c.byref(memory),memory.cb):raise c.WinError(c.get_last_error())
        return {'argv':command,'exit_code':proc.returncode,'seconds':round(time.perf_counter()-start,4),
                'peak_working_set':memory.peak,'stdout':stdout.decode('utf-8','replace'),'stderr':stderr.decode('utf-8','replace')}

def main():
    p=argparse.ArgumentParser(description=__doc__)
    for arg in ['encx','diffline','logx','out']:p.add_argument('--'+arg,required=True)
    a=p.parse_args()
    if os.name!='nt':p.error('本测量器需要 Windows 进程内存 API')
    out=Path(a.out).resolve();out.mkdir(parents=True,exist_ok=False)
    artifacts={n:{'path':str(Path(getattr(a,n)).resolve()),'sha256':digest(getattr(a,n))} for n in ['encx','diffline','logx']}
    for v in artifacts.values():v['version']=run([v['path'],'--version'])['stdout'].strip()
    result={'artifacts':artifacts,'encx':[],'diffline':[],'logx':[]}
    for collision in [False,True]:
        folder=out/('collision' if collision else 'control');folder.mkdir()
        src=folder/'sample.txt';src.write_bytes(b'alpha\nbeta\n')
        tmp=folder/'sample.txt.encx.tmp';sentinel=b'UNRELATED_FILE_DO_NOT_CHANGE'
        if collision:tmp.write_bytes(sentinel)
        record=run([artifacts['encx']['path'],'newline',str(src),'--to','crlf'])
        record.update(collision=collision,target_correct=src.read_bytes()==b'alpha\r\nbeta\r\n',
          unrelated_exists=tmp.exists(),unrelated_preserved=tmp.exists() and tmp.read_bytes()==sentinel)
        result['encx'].append(record)
    for n,equal in [(500,False),(1000,False),(2000,False),(2000,True)]:
        left=out/f'left-{n}.txt';right=out/f'right-{n}.txt'
        left.write_text(''.join(f'left-{i}\n' for i in range(n)),encoding='utf-8')
        right.write_text(''.join(f'right-{i}\n' for i in range(n)),encoding='utf-8')
        record=run([artifacts['diffline']['path'],str(left),str(left if equal else right),'-q'])
        record.update(lines_each=n,equal=equal,input_bytes=left.stat().st_size+(left if equal else right).stat().st_size)
        result['diffline'].append(record)
    line=b'2026-11-23T00:00:00Z INFO '+b'x'*75+b'\n'
    for mib in [1,4,16]:
        src=out/f'log-{mib}.txt';src.write_bytes(line*((mib*1024*1024)//len(line)))
        record=run([artifacts['logx']['path'],str(src),'--contains','NO_MATCH_SENTINEL','--json'])
        record.update(input_bytes=src.stat().st_size)
        result['logx'].append(record)
    for v in artifacts.values():
        if digest(v['path'])!=v['sha256']:raise RuntimeError('被测产物变化')
    result['controls_ok']=all(r['exit_code']==0 and r['target_correct'] for r in result['encx'])
    result['encx_collision_reproduced']=not result['encx'][1]['unrelated_preserved']
    result['scale_runs_ok']=all(r['exit_code']==(0 if r['equal'] else 1) for r in result['diffline']) and all(r['exit_code']==0 for r in result['logx'])
    (out/'summary.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps(result,ensure_ascii=False,indent=2))
    return 0 if result['controls_ok'] and result['scale_runs_ok'] else 1

if __name__=='__main__':raise SystemExit(main())
