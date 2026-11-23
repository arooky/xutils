"""跨工具 Windows 标准流外部行为门禁。只设置私有隐藏控制台，不改用户终端。
默认严格验收要求全部显示与路由通过；--diagnose 记录已知缺陷但仍拒绝控制失败、宿主改变和基础设施错误。仅执行指定工具的只读命令。
"""
import argparse
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
import os
from pathlib import Path
import subprocess
import shutil
import base64
import sys

class Coord(c.Structure):
    _fields_ = [('x', c.c_short), ('y', c.c_short)]
class Rect(c.Structure):
    _fields_ = [('left', c.c_short), ('top', c.c_short), ('right', c.c_short), ('bottom', c.c_short)]
class Character(c.Union):
    _fields_ = [('unicode', w.WCHAR), ('ascii', c.c_char)]
class Cell(c.Structure):
    _fields_ = [('char', Character), ('attributes', w.WORD)]
class Info(c.Structure):
    _fields_ = [('size', Coord), ('cursor', Coord), ('attr', w.WORD), ('window', Rect), ('maximum', Coord)]

def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def worker(request_file):
    import msvcrt
    request = json.loads(Path(request_file).read_text(encoding='utf-8-sig'))
    report = Path(request['report'])
    k = c.WinDLL('kernel32', use_last_error=True)
    k.CreateFileW.argtypes = [w.LPCWSTR,w.DWORD,w.DWORD,c.c_void_p,w.DWORD,w.DWORD,w.HANDLE]
    k.CreateFileW.restype = w.HANDLE
    k.GetConsoleScreenBufferInfo.argtypes = [w.HANDLE,c.POINTER(Info)]
    k.SetConsoleScreenBufferSize.argtypes = [w.HANDLE,Coord]
    k.SetConsoleCursorPosition.argtypes = [w.HANDLE,Coord]
    k.ReadConsoleOutputW.argtypes = [w.HANDLE,c.POINTER(Cell),Coord,Coord,c.POINTER(Rect)]
    k.WriteConsoleW.argtypes = [w.HANDLE,w.LPCWSTR,w.DWORD,c.POINTER(w.DWORD),c.c_void_p]
    k.WriteFile.argtypes = [w.HANDLE,c.c_void_p,w.DWORD,c.POINTER(w.DWORD),c.c_void_p]
    k.GetConsoleMode.argtypes = [w.HANDLE,c.POINTER(w.DWORD)]
    k.SetConsoleMode.argtypes = [w.HANDLE,w.DWORD]
    k.FillConsoleOutputCharacterW.argtypes = [w.HANDLE,w.WCHAR,w.DWORD,Coord,c.POINTER(w.DWORD)]
    k.GetConsoleOutputCP.restype = w.UINT
    def check(ok):
        if not ok: raise c.WinError(c.get_last_error())
    handle = k.CreateFileW('CONOUT$',0xC0000000,3,None,3,0,None)
    if handle == c.c_void_p(-1).value: raise c.WinError(c.get_last_error())
    fd = msvcrt.open_osfhandle(handle, os.O_RDWR | os.O_BINARY)
    os.set_inheritable(fd, True)
    inp = os.open('CONIN$',os.O_RDONLY | os.O_BINARY)
    os.set_inheritable(inp, True)
    try:
        info=Info(); check(k.GetConsoleScreenBufferInfo(handle,c.byref(info)))
        width=max(180,info.size.x); height=max(1200,info.size.y)
        check(k.SetConsoleScreenBufferSize(handle,Coord(width,height)))
        check(k.SetConsoleCP(request['cp']));check(k.SetConsoleOutputCP(request['cp']))
        mode=w.DWORD();check(k.GetConsoleMode(handle,c.byref(mode)))
        check(k.SetConsoleMode(handle,mode.value | 4))
        def clear():
            count=w.DWORD()
            check(k.FillConsoleOutputCharacterW(handle,' ',width*height,Coord(0,0),c.byref(count)))
            check(k.SetConsoleCursorPosition(handle,Coord(0,0)))
        def read():
            check(k.GetConsoleScreenBufferInfo(handle,c.byref(info)))
            if info.cursor.y >= height-2: raise RuntimeError('屏幕缓冲区不足，不能把截断当乱码')
            rows=info.cursor.y+1
            cells=(Cell*(width*rows))();region=Rect(0,0,width-1,rows-1)
            check(k.ReadConsoleOutputW(handle,cells,Coord(width,rows),Coord(0,0),c.byref(region)))
            # 逐物理单元读取，跳过全角字符的尾单元；不可按UTF-16字符数重切终端列宽。
            lines=[]
            for y in range(rows):
                lines.append(''.join(cell.char.unicode for cell in cells[y*width:(y+1)*width]
                    if not cell.attributes & 0x0200).rstrip())
            return '\n'.join(lines).strip().encode('utf-16-le','surrogatepass').decode('utf-16-le')
        # 正控制使用 Unicode API，负控制故意以另一代码页发送字节。
        clear(); sentinel='中文显示控制'; written=w.DWORD()
        check(k.WriteConsoleW(handle,sentinel,len(sentinel),c.byref(written),None))
        positive=read();clear()
        # 单独保存非 BMP Unicode 正控制，辨别屏幕读取 API 是否能还原补充平面。
        nonbmp='😀边界';check(k.WriteConsoleW(handle,nonbmp,4,c.byref(written),None))
        nonbmp_positive=read();clear()
        check(k.SetConsoleOutputCP(936))
        data=sentinel.encode('utf-8');check(k.WriteFile(handle,data,len(data),c.byref(written),None))
        negative=read();clear();check(k.SetConsoleOutputCP(request['cp']))
        reference=request.get('reference_text')
        reference_rendered=None
        if reference is not None:
            # 对超长非 BMP 场景先直接写同一 Unicode 文本；不使用产品输出构造期望。
            clear();check(k.WriteConsoleW(handle,reference,len(reference.encode('utf-16-le'))//2,c.byref(written),None))
            reference_rendered=read();clear()
        cmd=request['command']
        before=[k.GetConsoleCP(), k.GetConsoleOutputCP()]
        input_mode=w.DWORD();check(k.GetConsoleMode(msvcrt.get_osfhandle(inp),c.byref(input_mode)))
        output_mode=w.DWORD();check(k.GetConsoleMode(handle,c.byref(output_mode)))
        redirects=request.get('redirects', 'console')
        files={}
        handles={}
        for channel in ['stdout','stderr']:
            if redirects in ['files', channel+'-file']:
                path=report.with_name(report.stem+'-'+channel+'.bin')
                handles[channel]=path.open('wb')
                files[channel]=path
        with subprocess.Popen(cmd,stdin=inp,stdout=handles.get('stdout',fd),stderr=handles.get('stderr',fd),env={**os.environ,'NO_COLOR':'1'}) as child:
            try: code=child.wait(timeout=20)
            except subprocess.TimeoutExpired:
                child.kill();child.wait();raise
        for stream in handles.values(): stream.close()
        rendered=read();after=[k.GetConsoleCP(), k.GetConsoleOutputCP()]
        input_after=w.DWORD();check(k.GetConsoleMode(msvcrt.get_osfhandle(inp),c.byref(input_after)))
        output_after=w.DWORD();check(k.GetConsoleMode(handle,c.byref(output_after)))
        channel=request.get('channel','stdout')
        file_data={name:path.read_bytes() for name,path in files.items()}
        file_text={};utf8_ok=True
        for name,data in file_data.items():
            try:file_text[name]=data.decode('utf-8')
            except UnicodeDecodeError:
                utf8_ok=False;file_text[name]=data.decode('utf-8','replace')
        expected_text=file_text[channel] if channel in files else rendered
        routes_ok=all(not text for name,text in file_text.items() if name != channel)
        if channel in files: routes_ok=routes_ok and not rendered
        bytes_ok=utf8_ok and all(not data.startswith(b'\xef\xbb\xbf') for data in file_data.values())
        has_expected=request['expected'] in expected_text
        reference_ok=True
        if reference is not None:
            if channel in files:
                reference_ok=file_text[channel]==reference
            else:
                reference_ok=rendered==reference_rendered and '边界' in rendered
                has_expected=reference_ok

        report.write_text(json.dumps({'command':cmd,'exit_code':code,'cp_before':before,'cp_after':after,
          'console_mode':mode.value|4,'modes_before':[input_mode.value,output_mode.value],'modes_after':[input_after.value,output_after.value],'nonbmp_positive':nonbmp_positive,'positive':positive,'negative':negative,'rendered':rendered,
          'has_expected':has_expected,'expected':request['expected'],'reference_ok':reference_ok,
          'reference_rendered':reference_rendered,
          'redirects':redirects,'files':{name:str(path) for name,path in files.items()},
          'file_text':file_text,'routes_ok':routes_ok,'bytes_ok':bytes_ok,'utf8_ok':utf8_ok,
          'controls_ok':positive==sentinel and negative!=sentinel},ensure_ascii=False,indent=2),encoding='utf-8')
    finally:
        os.close(inp);os.close(fd)

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--worker');p.add_argument('--config');p.add_argument('--pwsh');p.add_argument('--out');p.add_argument('--diagnose',action='store_true')
    args=p.parse_args()
    if os.name!='nt':p.error('真实控制台门禁需要Windows')
    if args.worker:return worker(args.worker)
    if not args.config or not args.pwsh or not args.out:p.error('需要config、pwsh、out')
    specs=json.loads(Path(args.config).read_text(encoding='utf-8-sig'));out=Path(args.out).resolve();out.mkdir(parents=True,exist_ok=False);rows=[];artifacts=[];parent=c.WinDLL('kernel32');before=[parent.GetConsoleCP(),parent.GetConsoleOutputCP()]
    for ai,spec in enumerate(specs['artifacts']):
        exe=str(Path(spec['path']).resolve());initial=digest(exe);si=subprocess.STARTUPINFO();si.dwFlags=subprocess.STARTF_USESHOWWINDOW;si.wShowWindow=0
        ver=subprocess.run([exe,'--version'],capture_output=True,timeout=10,startupinfo=si,creationflags=subprocess.CREATE_NEW_CONSOLE)
        artifacts.append(dict(tool=spec['tool'],path=exe,sha256=initial,version=ver.stdout.decode('utf-8','replace').strip(),source=spec.get('source','指定产物；不据版本号猜来源提交')))
        for ci,case in enumerate(spec['cases']):
            pipe=subprocess.run([exe,*case['args']],capture_output=True,timeout=20,env={**os.environ,'NO_COLOR':'1'},startupinfo=si,creationflags=subprocess.CREATE_NEW_CONSOLE)
            utf8=True
            try:o=pipe.stdout.decode('utf-8');e=pipe.stderr.decode('utf-8')
            except UnicodeDecodeError:utf8=False;o=pipe.stdout.decode('utf-8','replace');e=pipe.stderr.decode('utf-8','replace')
            selected=o if case['channel']=='stdout' else e
            row=dict(tool=spec['tool'],case=ci,mode='pipe',command=[exe,*case['args']],exit_code=pipe.returncode,expected_exit=case['exit_code'],has_expected=case['contains'] in selected,utf8_ok=utf8,bytes_ok=utf8 and not pipe.stdout.startswith(b'\xef\xbb\xbf') and not pipe.stderr.startswith(b'\xef\xbb\xbf'),routes_ok=not(e if case['channel']=='stdout' else o))
            row['passed']=row['exit_code']==row['expected_exit'] and row['has_expected'] and row['bytes_ok'] and row['routes_ok'];rows.append(row)
            (out/f'{ai}-{ci}-pipe-stdout.bin').write_bytes(pipe.stdout);(out/f'{ai}-{ci}-pipe-stderr.bin').write_bytes(pipe.stderr)
            for cp in [936,65001]:
                for shell in ['native','pwsh']:
                    for redirects in ['console','stdout-file','stderr-file','files']:
                        name=f'{ai}-{ci}-{cp}-{shell}-{redirects}';cmd=[exe,*case['args']]
                        if shell=='pwsh':
                            quote=lambda v:"'"+v.replace("'","''")+"'"
                            cmd=[args.pwsh,'-NoProfile','-NonInteractive','-Command','& '+' '.join(quote(v) for v in cmd)+'; exit $LASTEXITCODE']
                        req=out/(name+'-request.json');target=out/(name+'.json');req.write_text(json.dumps(dict(command=cmd,cp=cp,expected=case['contains'],report=str(target),channel=case['channel'],redirects=redirects),ensure_ascii=False),encoding='utf-8')
                        si=subprocess.STARTUPINFO();si.dwFlags=subprocess.STARTF_USESHOWWINDOW;si.wShowWindow=0
                        child=subprocess.run([sys.executable,str(Path(__file__).resolve()),'--worker',str(req)],startupinfo=si,creationflags=subprocess.CREATE_NEW_CONSOLE,capture_output=True,timeout=35)
                        if child.returncode or not target.exists():row=dict(tool=spec['tool'],case=ci,mode=shell,cp=cp,redirects=redirects,passed=False,infrastructure_error=child.stderr.decode('utf-8','replace'))
                        else:
                            row=json.loads(target.read_text(encoding='utf-8'));row.update(tool=spec['tool'],case=ci,mode=shell,expected_exit=case['exit_code'],evidence=str(target));row['passed']=row['has_expected'] and row['controls_ok'] and row['exit_code']==case['exit_code'] and row['cp_before']==row['cp_after'] and row['modes_before']==row['modes_after'] and row['routes_ok'] and row['bytes_ok']
                        rows.append(row)
        if digest(exe)!=initial:raise RuntimeError('被测产物被替换')
    after=[parent.GetConsoleCP(),parent.GetConsoleOutputCP()];controls=all(r.get('controls_ok',False) for r in rows if r['mode']!='pipe' and 'infrastructure_error' not in r)
    result=dict(artifacts=artifacts,records=rows,parent_before=before,parent_after=after,controls_ok=controls,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows),diagnose=args.diagnose,scope='经典隐藏Windows控制台中文字符与UTF8流；诊断模式允许缺陷用于取证，不等于产品验收通过；非BMPglyph和用户profile不在此观察器覆盖内')
    (out/'summary.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps({k:result[k] for k in ['artifacts','passed','failed','controls_ok','diagnose']},ensure_ascii=False,indent=2))
    infrastructure=any('infrastructure_error' in r for r in rows)
    return 0 if controls and before==after and not infrastructure and (args.diagnose or result['failed']==0) else 1

if __name__=='__main__':sys.exit(main())
