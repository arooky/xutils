"""独立子进程OS峰值：Windows内核历史峰值、Linux wait4 ru_maxrss；不拿GC后差值冒充峰值。"""
import argparse
import ctypes
import json
import os
import pathlib
import subprocess
import time

parser=argparse.ArgumentParser()
parser.add_argument('--probe',required=True)
parser.add_argument('--root',required=True)
parser.add_argument('--counts',default='10000,200000,1000000')
args=parser.parse_args()
root=pathlib.Path(args.root).resolve()
root.mkdir(parents=True,exist_ok=True)
records=[]

if os.name=='nt':
    from ctypes import wintypes
    class Counters(ctypes.Structure):
        _fields_=[('cb',wintypes.DWORD),('PageFaultCount',wintypes.DWORD)]+[(name,ctypes.c_size_t) for name in ('PeakWorkingSetSize','WorkingSetSize','QuotaPeakPagedPoolUsage','QuotaPagedPoolUsage','QuotaPeakNonPagedPoolUsage','QuotaNonPagedPoolUsage','PagefileUsage','PeakPagefileUsage','PrivateUsage')]
    get_memory=ctypes.WinDLL('psapi',use_last_error=True).GetProcessMemoryInfo
    get_memory.argtypes=[wintypes.HANDLE,ctypes.POINTER(Counters),wintypes.DWORD]
    get_memory.restype=wintypes.BOOL

for count in map(int,args.counts.split(',')):
    temporary=root/str(count)
    temporary.mkdir(exist_ok=True)
    assert not list(temporary.iterdir()),'拒绝使用非空任务目录'
    command=[str(pathlib.Path(args.probe).resolve()),str(count),str(temporary)]
    process=subprocess.Popen(command,stdout=subprocess.PIPE,stderr=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW if os.name=='nt' else 0)
    peak_working_set=0
    peak_private_commit=0
    max_files=0
    deadline=time.monotonic()+60
    try:
        while True:
            max_files=max(max_files,sum(p.is_file() for p in temporary.rglob('*')))
            if os.name=='nt':
                counters=Counters();counters.cb=ctypes.sizeof(counters)
                if get_memory(int(process._handle),ctypes.byref(counters),counters.cb):
                    peak_working_set=max(peak_working_set,counters.PeakWorkingSetSize)
                    peak_private_commit=max(peak_private_commit,counters.PeakPagefileUsage)
                if process.poll() is not None:break
            else:
                pid,status,usage=os.wait4(process.pid,os.WNOHANG)
                if pid:
                    process.returncode=os.waitstatus_to_exitcode(status)
                    peak_working_set=usage.ru_maxrss*1024
                    break
            assert time.monotonic()<deadline,'独立峰值子进程超过60秒'
            time.sleep(.002)
        stdout=process.stdout.read().decode('utf-8')
        stderr=process.stderr.read().decode('utf-8','replace')
        assert process.returncode==0,(process.returncode,stdout,stderr)
        result=json.loads(stdout)
        assert result['records']==count and result['private_files_after']==0
        assert peak_working_set>0 and max_files<=2
        result.update(command=command,peak_working_set_bytes=peak_working_set,peak_private_commit_bytes=peak_private_commit if os.name=='nt' else None,private_files_observed_max=max_files,
                      peak_source='GetProcessMemoryInfo: PeakWorkingSetSize/PeakPagefileUsage内核历史峰值（2ms读取）' if os.name=='nt' else 'wait4单个子进程rusage.ru_maxrss，Linux单位KiB',
                      scope='整个独立进程，包含生产Retry历史记录、完整JSON暂存/预检/发布到Discard及清理；假Runner排除外部命令执行')
        records.append(result)
    finally:
        if process.returncode is None:
            process.kill()
            process.wait()
print(json.dumps(records,ensure_ascii=False,indent=2))
