using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CodexZhLauncher
{
    internal sealed class CodexProbeResult
    {
        public bool Exited;
        public CodexProcessInfo Identity;
        public string Detail;
    }

    // A held handle refers to one process object, even after Windows reuses its PID.
    // No VM_READ, termination, or administrator permission is requested.
    internal sealed class CodexProcessProbe : IDisposable
    {
        private readonly SafeProcessHandle handle;
        private readonly int id;
        private readonly int openError;

        internal CodexProcessProbe(int processId)
        {
            id=processId;
            handle=OpenProcess(0x00100000 | 0x1000,false,processId); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
            if(handle.IsInvalid)openError=Marshal.GetLastWin32Error();
        }

        internal CodexProbeResult Read()
        {
            if(handle.IsInvalid)return new CodexProbeResult {Exited=openError==87,Detail=Error("OpenProcess",openError)};
            var wait=WaitForSingleObject(handle,0);
            if(wait==0)return new CodexProbeResult {Exited=true,Detail="Process handle signaled"};
            if(wait!=258)return new CodexProbeResult {Detail=Error("WaitForSingleObject",Marshal.GetLastWin32Error())};
            var path=new StringBuilder(32768);var size=path.Capacity;
            if(!QueryFullProcessImageName(handle,0,path,ref size))
                return new CodexProbeResult {Detail=Error("QueryFullProcessImageName",Marshal.GetLastWin32Error())};
            long created,exit,kernel,user;
            if(!GetProcessTimes(handle,out created,out exit,out kernel,out user))
                return new CodexProbeResult {Detail=Error("GetProcessTimes",Marshal.GetLastWin32Error())};
            if(WaitForSingleObject(handle,0)==0)return new CodexProbeResult {Exited=true,Detail="Exited during identity query"};
            return new CodexProbeResult {Identity=new CodexProcessInfo {
                Id=id,ExecutablePath=Path.GetFullPath(path.ToString()),
                Name=Path.GetFileNameWithoutExtension(path.ToString()),StartTimeUtcTicks=DateTime.FromFileTimeUtc(created).Ticks
            },Detail="Identity verified"};
        }

        private static string Error(string api,int code){return api+" Win32="+code+" "+new Win32Exception(code).Message;}
        public void Dispose(){handle.Dispose();}

        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int processId);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process,int flags,StringBuilder path,ref int size);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exit,out long kernel,out long user);
    }
}
