using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Newerx;
/// <summary>响应文件需要读取内容；同句柄核定普通文件，保留合法文件链接和原共享读语义。</summary>
internal static partial class ResponseFileInput
{
 internal static Stream Open(string path)
 {
  SafeFileHandle handle;
  if(OperatingSystem.IsWindows()) handle=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  else
  {
   int flags=OperatingSystem.IsMacOS()?0x4|0x20000|0x1000000:0x800|0x100|0x80000;
   int fd;do{fd=NativeOpen(path,flags);}while(fd<0&&Marshal.GetLastPInvokeError()==4);
   if(fd<0)throw new IOException("无法打开响应文件");
   handle=new SafeFileHandle(fd,true);
  }
  try
  {
   if(OperatingSystem.IsWindows())
   {
    if((GetFileType(handle)&0x7fff)!=1||(File.GetAttributes(handle)&FileAttributes.Directory)!=0)
     throw NewerxException.Usage($"响应文件必须是普通文件：'{path}'");
   }
   else
   {
    if(!IsRegular(handle))throw NewerxException.Usage($"响应文件必须是普通文件：'{path}'");
    string? disabled=Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING");
    if(disabled!="1"&&!string.Equals(disabled,"true",StringComparison.OrdinalIgnoreCase))
    {
     int rc;do{rc=FLock(handle.DangerousGetHandle().ToInt32(),1|4);}while(rc<0&&Marshal.GetLastPInvokeError()==4);
     if(rc<0&&Marshal.GetLastPInvokeError()==(OperatingSystem.IsMacOS()?35:11))throw new IOException("响应文件已被独占");
    }
   }
   return new FileStream(handle,FileAccess.Read);
  }
  catch{handle.Dispose();throw;}
 }
 private static unsafe bool IsRegular(SafeFileHandle handle)
 {
  byte* buffer=stackalloc byte[512];new Span<byte>(buffer,512).Clear();
  if(OperatingSystem.IsLinux())
  {
   try
   {
    if(Statx(handle.DangerousGetHandle().ToInt32(),"",0x1000,1,(nint)buffer)==0&&(*(uint*)buffer&1)!=0)
     return (*(ushort*)(buffer+28)&0xf000)==0x8000;
   }
   catch(EntryPointNotFoundException){}
  }
  if(FStat(handle.DangerousGetHandle().ToInt32(),(nint)buffer)!=0)throw new IOException("无法读取响应文件类型");
  int offset=OperatingSystem.IsMacOS()?4:RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64?16:24;
  uint mode=OperatingSystem.IsMacOS()?*(ushort*)(buffer+offset):*(uint*)(buffer+offset);
  return (mode&0xf000)==0x8000;
 }
 [LibraryImport("libc",EntryPoint="open",StringMarshalling=StringMarshalling.Utf8,SetLastError=true)]private static partial int NativeOpen(string path,int flags);
 [LibraryImport("libc",EntryPoint="statx",StringMarshalling=StringMarshalling.Utf8,SetLastError=true)]private static partial int Statx(int fd,string path,int flags,uint mask,nint buffer);
 [LibraryImport("libc",EntryPoint="fstat",SetLastError=true)]private static partial int FStat(int fd,nint buffer);
 [LibraryImport("libc",EntryPoint="flock",SetLastError=true)]private static partial int FLock(int fd,int operation);
 [LibraryImport("kernel32.dll",SetLastError=true)]private static partial uint GetFileType(SafeFileHandle handle);
}
