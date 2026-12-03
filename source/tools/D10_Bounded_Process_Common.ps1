# Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
# SPDX-License-Identifier: GPL-3.0-only
# See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function ConvertTo-D10WindowsProcessArgument {
    param([AllowEmptyString()][string]$Value)
    if ($null -eq $Value) { return '""' }
    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') { return $Value }
    $builder = New-Object Text.StringBuilder
    [void]$builder.Append('"')
    $slashes = 0
    foreach ($ch in $Value.ToCharArray()) {
        if ($ch -eq '\') { $slashes++; continue }
        if ($ch -eq '"') {
            [void]$builder.Append(('\' * ($slashes * 2 + 1)))
            [void]$builder.Append('"')
            $slashes = 0
            continue
        }
        if ($slashes -gt 0) { [void]$builder.Append(('\' * $slashes)); $slashes = 0 }
        [void]$builder.Append($ch)
    }
    if ($slashes -gt 0) { [void]$builder.Append(('\' * ($slashes * 2))) }
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Initialize-D10JobProcessInterop {
    if ('D10MotionControl.Native.JobProcessRunner' -as [type]) { return }
    $source = @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace D10MotionControl.Native
{
    public sealed class JobProcessResult
    {
        public int ExitCode;
        public string StdOut = "";
        public string StdErr = "";
        public bool TimedOut;
        public bool JobDrained;
    }

    public static class JobProcessRunner
    {
        private const uint CREATE_SUSPENDED = 0x00000004;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        private const uint STARTF_USESTDHANDLES = 0x00000100;
        private const uint HANDLE_FLAG_INHERIT = 0x00000001;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
        private const int JobObjectBasicAccountingInformation = 1;
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_QUERY = 0x0004;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint WAIT_TIMEOUT = 0x00000102;
        private const uint INFINITE = 0xFFFFFFFF;
        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private const int ERROR_FILE_NOT_FOUND = 2;
        private const int ERROR_INSUFFICIENT_BUFFER = 122;
        private const int ERROR_ALREADY_EXISTS = 183;
        private static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = new IntPtr(0x00020002);

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
        {
            public long TotalUserTime;
            public long TotalKernelTime;
            public long ThisPeriodTotalUserTime;
            public long ThisPeriodTotalKernelTime;
            public uint TotalPageFaultCount;
            public uint TotalProcesses;
            public uint ActiveProcesses;
            public uint TotalTerminatedProcesses;
        }

        [DllImport("kernel32.dll")]
        private static extern void SetLastError(uint dwErrCode);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenJobObject(uint dwDesiredAccess, bool bInheritHandle, string lpName);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength, IntPtr lpReturnLength);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessWEx(string lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, uint dwFlags, ref IntPtr lpSize);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr Attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);
        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr hThread);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, uint nSize);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, ref SECURITY_ATTRIBUTES lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        private static void Win32Check(bool ok, string operation)
        {
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error(), operation);
        }

        private static IntPtr CreateKillOnCloseJob(string jobName)
        {
            // CreateJobObject reports an existing named object through last-error even though
            // the call itself succeeds. Clear stale thread last-error before the call so an
            // unrelated earlier Win32 failure cannot be mistaken for ERROR_ALREADY_EXISTS.
            SetLastError(0);
            IntPtr job = CreateJobObject(IntPtr.Zero, jobName);
            if (job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject");
            int createError = Marshal.GetLastWin32Error();
            if (createError == ERROR_ALREADY_EXISTS)
            {
                CloseHandle(job);
                throw new InvalidOperationException("D10 process-containment job already exists: " + jobName);
            }

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                Win32Check(SetInformationJobObject(job, JobObjectExtendedLimitInformation, buffer, (uint)size), "SetInformationJobObject(KILL_ON_JOB_CLOSE)");
            }
            catch
            {
                CloseHandle(job);
                throw;
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return job;
        }

        private static uint ActiveProcessCount(IntPtr job)
        {
            int size = Marshal.SizeOf(typeof(JOBOBJECT_BASIC_ACCOUNTING_INFORMATION));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Win32Check(QueryInformationJobObject(job, JobObjectBasicAccountingInformation, buffer, (uint)size, IntPtr.Zero), "QueryInformationJobObject");
                var info = (JOBOBJECT_BASIC_ACCOUNTING_INFORMATION)Marshal.PtrToStructure(buffer, typeof(JOBOBJECT_BASIC_ACCOUNTING_INFORMATION));
                return info.ActiveProcesses;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static bool WaitForJobEmpty(IntPtr job, int timeoutMs)
        {
            int waited = 0;
            while (waited <= timeoutMs)
            {
                if (ActiveProcessCount(job) == 0) return true;
                Thread.Sleep(50);
                waited += 50;
            }
            return ActiveProcessCount(job) == 0;
        }

        public static bool IsNamedJobQuiescent(string jobName)
        {
            if (String.IsNullOrWhiteSpace(jobName)) return true;
            IntPtr job = OpenJobObject(JOB_OBJECT_QUERY, false, jobName);
            if (job == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == ERROR_FILE_NOT_FOUND) return true;
                throw new Win32Exception(error, "OpenJobObject");
            }
            try { return ActiveProcessCount(job) == 0; }
            finally { CloseHandle(job); }
        }

        public static JobProcessResult Run(string executable, string commandLine, string workingDirectory, int timeoutMs, int descendantDrainMs, bool interactive, string jobName)
        {
            if (timeoutMs < 1) throw new ArgumentOutOfRangeException("timeoutMs");
            if (descendantDrainMs < 0) throw new ArgumentOutOfRangeException("descendantDrainMs");
            if (String.IsNullOrWhiteSpace(jobName)) throw new ArgumentException("jobName");

            IntPtr job = IntPtr.Zero;
            IntPtr stdoutRead = IntPtr.Zero, stdoutWrite = IntPtr.Zero;
            IntPtr stderrRead = IntPtr.Zero, stderrWrite = IntPtr.Zero;
            IntPtr stdinNull = IntPtr.Zero;
            IntPtr attributeList = IntPtr.Zero;
            bool attributeListInitialized = false;
            IntPtr inheritedHandleList = IntPtr.Zero;
            PROCESS_INFORMATION pi = new PROCESS_INFORMATION();
            Thread stdoutThread = null, stderrThread = null;
            string stdout = "", stderr = "";
            Exception stdoutError = null, stderrError = null;

            try
            {
                job = CreateKillOnCloseJob(jobName);
                var si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                uint flags = CREATE_SUSPENDED;

                if (!interactive)
                {
                    var sa = new SECURITY_ATTRIBUTES();
                    sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
                    sa.bInheritHandle = true;
                    Win32Check(CreatePipe(out stdoutRead, out stdoutWrite, ref sa, 0), "CreatePipe(stdout)");
                    Win32Check(CreatePipe(out stderrRead, out stderrWrite, ref sa, 0), "CreatePipe(stderr)");
                    Win32Check(SetHandleInformation(stdoutRead, HANDLE_FLAG_INHERIT, 0), "SetHandleInformation(stdout)");
                    Win32Check(SetHandleInformation(stderrRead, HANDLE_FLAG_INHERIT, 0), "SetHandleInformation(stderr)");
                    stdinNull = CreateFileW("NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, ref sa, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
                    if (stdinNull == INVALID_HANDLE_VALUE) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateFileW(NUL stdin)");
                    si.dwFlags |= (int)STARTF_USESTDHANDLES;
                    si.hStdInput = stdinNull;
                    si.hStdOutput = stdoutWrite;
                    si.hStdError = stderrWrite;
                    flags |= CREATE_NO_WINDOW;
                }

                var mutableCommandLine = new StringBuilder(commandLine);
                if (!interactive)
                {
                    // bInheritHandles=true without a handle allow-list leaks every inheritable handle
                    // owned by the hosting PowerShell into the child. Use STARTUPINFOEX so only the
                    // three standard-stream handles required by this command are inherited.
                    IntPtr attributeBytes = IntPtr.Zero;
                    bool sizeProbe = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeBytes);
                    int sizeProbeError = Marshal.GetLastWin32Error();
                    if (sizeProbe || sizeProbeError != ERROR_INSUFFICIENT_BUFFER || attributeBytes == IntPtr.Zero)
                        throw new Win32Exception(sizeProbeError, "InitializeProcThreadAttributeList(size)");
                    attributeList = Marshal.AllocHGlobal(attributeBytes);
                    Win32Check(InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeBytes), "InitializeProcThreadAttributeList");
                    attributeListInitialized = true;

                    IntPtr[] handles = new IntPtr[] { stdinNull, stdoutWrite, stderrWrite };
                    inheritedHandleList = Marshal.AllocHGlobal(IntPtr.Size * handles.Length);
                    for (int i = 0; i < handles.Length; i++) Marshal.WriteIntPtr(inheritedHandleList, i * IntPtr.Size, handles[i]);
                    Win32Check(UpdateProcThreadAttribute(attributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, inheritedHandleList,
                        new IntPtr(IntPtr.Size * handles.Length), IntPtr.Zero, IntPtr.Zero), "UpdateProcThreadAttribute(HANDLE_LIST)");

                    var six = new STARTUPINFOEX();
                    si.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                    six.StartupInfo = si;
                    six.lpAttributeList = attributeList;
                    flags |= EXTENDED_STARTUPINFO_PRESENT;
                    Win32Check(CreateProcessWEx(executable, mutableCommandLine, IntPtr.Zero, IntPtr.Zero, true, flags, IntPtr.Zero,
                        String.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory, ref six, out pi), "CreateProcessW(STARTUPINFOEX)");
                }
                else
                {
                    Win32Check(CreateProcessW(executable, mutableCommandLine, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero,
                        String.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory, ref si, out pi), "CreateProcessW");
                }

                if (!AssignProcessToJobObject(job, pi.hProcess))
                {
                    int assignError = Marshal.GetLastWin32Error();
                    // The process was intentionally created suspended. If assignment fails, it is not
                    // protected by KILL_ON_JOB_CLOSE; explicitly terminate it before dropping our handles.
                    if (!TerminateProcess(pi.hProcess, 0xD13u))
                    {
                        int terminateError = Marshal.GetLastWin32Error();
                        throw new Win32Exception(terminateError, "AssignProcessToJobObject failed and the suspended process could not be terminated");
                    }
                    uint cleanupWait = WaitForSingleObject(pi.hProcess, 5000);
                    if (cleanupWait != WAIT_OBJECT_0)
                        throw new IOException("AssignProcessToJobObject failed and the suspended process did not terminate within the cleanup deadline.");
                    throw new Win32Exception(assignError, "AssignProcessToJobObject");
                }

                if (!interactive)
                {
                    CloseHandle(stdoutWrite); stdoutWrite = IntPtr.Zero;
                    CloseHandle(stderrWrite); stderrWrite = IntPtr.Zero;
                    IntPtr localOutRead = stdoutRead; stdoutRead = IntPtr.Zero;
                    IntPtr localErrRead = stderrRead; stderrRead = IntPtr.Zero;
                    stdoutThread = new Thread(delegate() {
                        try {
                            using (var fs = new FileStream(new SafeFileHandle(localOutRead, true), FileAccess.Read, 4096, false))
                            using (var reader = new StreamReader(fs, Console.OutputEncoding, true)) stdout = reader.ReadToEnd();
                        } catch (Exception ex) { stdoutError = ex; }
                    });
                    stderrThread = new Thread(delegate() {
                        try {
                            using (var fs = new FileStream(new SafeFileHandle(localErrRead, true), FileAccess.Read, 4096, false))
                            using (var reader = new StreamReader(fs, Console.OutputEncoding, true)) stderr = reader.ReadToEnd();
                        } catch (Exception ex) { stderrError = ex; }
                    });
                    stdoutThread.IsBackground = true; stderrThread.IsBackground = true;
                    stdoutThread.Start(); stderrThread.Start();
                }

                uint resume = ResumeThread(pi.hThread);
                if (resume == 0xFFFFFFFF) throw new Win32Exception(Marshal.GetLastWin32Error(), "ResumeThread");
                CloseHandle(pi.hThread); pi.hThread = IntPtr.Zero;

                uint wait = WaitForSingleObject(pi.hProcess, (uint)timeoutMs);
                bool timedOut = wait == WAIT_TIMEOUT;
                if (wait != WAIT_OBJECT_0 && wait != WAIT_TIMEOUT) throw new Win32Exception(Marshal.GetLastWin32Error(), "WaitForSingleObject(process)");

                if (timedOut)
                {
                    Win32Check(TerminateJobObject(job, 0xD10u), "TerminateJobObject(timeout)");
                    WaitForSingleObject(pi.hProcess, 5000);
                }

                uint exitCode;
                Win32Check(GetExitCodeProcess(pi.hProcess, out exitCode), "GetExitCodeProcess");

                bool jobDrained;
                if (timedOut)
                {
                    jobDrained = WaitForJobEmpty(job, 5000);
                }
                else if (interactive)
                {
                    jobDrained = WaitForJobEmpty(job, descendantDrainMs);
                    if (!jobDrained)
                    {
                        Win32Check(TerminateJobObject(job, 0xD11u), "TerminateJobObject(descendant drain timeout)");
                        jobDrained = WaitForJobEmpty(job, 5000);
                    }
                }
                else
                {
                    // A non-interactive command is complete when its root exits. Any lingering descendants
                    // are not allowed to escape the bounded call; terminate the job before returning output.
                    if (ActiveProcessCount(job) != 0)
                    {
                        Win32Check(TerminateJobObject(job, 0xD12u), "TerminateJobObject(root exited with descendants)");
                    }
                    jobDrained = WaitForJobEmpty(job, 5000);
                }

                if (stdoutThread != null && !stdoutThread.Join(5000)) throw new IOException("stdout pipe remained open after contained process termination.");
                if (stderrThread != null && !stderrThread.Join(5000)) throw new IOException("stderr pipe remained open after contained process termination.");
                if (stdoutError != null) throw new IOException("stdout capture failed.", stdoutError);
                if (stderrError != null) throw new IOException("stderr capture failed.", stderrError);

                return new JobProcessResult { ExitCode = unchecked((int)exitCode), StdOut = stdout ?? "", StdErr = stderr ?? "", TimedOut = timedOut, JobDrained = jobDrained };
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                if (stdoutRead != IntPtr.Zero) CloseHandle(stdoutRead);
                if (stdoutWrite != IntPtr.Zero) CloseHandle(stdoutWrite);
                if (stderrRead != IntPtr.Zero) CloseHandle(stderrRead);
                if (stderrWrite != IntPtr.Zero) CloseHandle(stderrWrite);
                if (stdinNull != IntPtr.Zero && stdinNull != INVALID_HANDLE_VALUE) CloseHandle(stdinNull);
                if (attributeList != IntPtr.Zero) {
                    if (attributeListInitialized) DeleteProcThreadAttributeList(attributeList);
                    Marshal.FreeHGlobal(attributeList);
                }
                if (inheritedHandleList != IntPtr.Zero) Marshal.FreeHGlobal(inheritedHandleList);
                // KILL_ON_JOB_CLOSE is the crash boundary: if the hosting PowerShell is killed,
                // Windows closes this last handle and terminates any contained descendants.
                if (job != IntPtr.Zero) CloseHandle(job);
            }
        }
    }
}
'@
    Add-Type -TypeDefinition $source -Language CSharp
}

function Get-D10CurrentMutationJobName {
    if (Get-Command Get-D10ActiveDriverTransactionV2 -ErrorAction SilentlyContinue) {
        $transaction = Get-D10ActiveDriverTransactionV2
        if ($null -ne $transaction) {
            $property = $transaction.PSObject.Properties['MutationJobName']
            if ($null -ne $property -and -not [string]::IsNullOrWhiteSpace([string]$property.Value)) {
                return [string]$property.Value
            }
        }
    }
    return ''
}

function New-D10BoundedJobName {
    $transactionJob = Get-D10CurrentMutationJobName
    if (-not [string]::IsNullOrWhiteSpace($transactionJob)) { return $transactionJob }
    return 'Local\D10MotionControl.Bounded.' + [Guid]::NewGuid().ToString('N')
}

function Test-D10NamedJobQuiescent {
    param([Parameter(Mandatory)][string]$JobName)
    Initialize-D10JobProcessInterop
    return [D10MotionControl.Native.JobProcessRunner]::IsNamedJobQuiescent($JobName)
}

function Get-D10TrustedWindowsSystemExecutablePath {
    param([Parameter(Mandatory)][string]$FileName)
    $systemDirectory = [Environment]::GetFolderPath([Environment+SpecialFolder]::System)
    if ([string]::IsNullOrWhiteSpace($systemDirectory) -or -not [IO.Path]::IsPathRooted($systemDirectory)) {
        throw 'Windows system directory is unavailable; refusing to resolve a privileged inbox executable from PATH.'
    }
    $systemDirectory = [IO.Path]::GetFullPath($systemDirectory).TrimEnd([char[]]@('\','/'))
    if (-not (Test-Path -LiteralPath $systemDirectory -PathType Container)) {
        throw "Windows system directory does not exist: $systemDirectory"
    }
    $candidate = [IO.Path]::GetFullPath((Join-Path $systemDirectory $FileName))
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        throw "Trusted Windows inbox executable is missing: $candidate"
    }
    return $candidate
}

function Get-D10TrustedDotNetExecutablePath {
    $programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
    if ([string]::IsNullOrWhiteSpace($programFiles) -or -not [IO.Path]::IsPathRooted($programFiles)) {
        throw 'Windows Program Files known folder is unavailable; refusing to resolve dotnet.exe from PATH.'
    }
    $programFiles = [IO.Path]::GetFullPath($programFiles).TrimEnd([char[]]@('\','/'))
    $candidate = [IO.Path]::GetFullPath((Join-Path $programFiles 'dotnet\dotnet.exe'))
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        throw "Trusted x64 .NET SDK host is missing from the standard Program Files location: $candidate"
    }
    return $candidate
}

function Resolve-D10BoundedExecutablePath {
    param([Parameter(Mandatory)][string]$Executable)
    if ([string]::IsNullOrWhiteSpace($Executable)) { throw 'Bounded executable path must not be empty.' }

    if ([IO.Path]::IsPathRooted($Executable)) {
        $resolved = [IO.Path]::GetFullPath($Executable)
        if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) { throw "Bounded executable is missing: $resolved" }
        return $resolved
    }

    if ($Executable.IndexOfAny([char[]]@('\','/')) -ge 0) {
        throw "Bounded executable '$Executable' is relative. Privileged external tools must use an absolute path; current-directory resolution is forbidden."
    }

    switch ($Executable.ToLowerInvariant()) {
        'pnputil.exe' { return Get-D10TrustedWindowsSystemExecutablePath -FileName 'pnputil.exe' }
        'reg.exe'     { return Get-D10TrustedWindowsSystemExecutablePath -FileName 'reg.exe' }
        'cmd.exe'     { return Get-D10TrustedWindowsSystemExecutablePath -FileName 'cmd.exe' }
        'powershell.exe' {
            $windowsRoot = [Environment]::GetFolderPath([Environment+SpecialFolder]::Windows)
            if ([string]::IsNullOrWhiteSpace($windowsRoot) -or -not [IO.Path]::IsPathRooted($windowsRoot)) {
                throw 'Windows known-folder root is unavailable; refusing to resolve powershell.exe from PSHOME or PATH.'
            }
            $candidate = [IO.Path]::GetFullPath((Join-Path $windowsRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'))
            if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
                throw "Trusted 64-bit Windows PowerShell is missing: $candidate"
            }
            return $candidate
        }
        'dotnet.exe' { return Get-D10TrustedDotNetExecutablePath }
    }

    throw "Bare executable '$Executable' is not a trusted D10 executable identity. Supply an absolute path instead of relying on inherited PATH."
}

function Invoke-D10BoundedProcess {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Executable,
        [string[]]$Arguments = @(),
        [int]$TimeoutSeconds = 120,
        [int[]]$AllowedExitCodes = @(0),
        [string]$WorkingDirectory = '',
        [string]$Label = 'external process',
        [string]$JobName = ''
    )
    if ($TimeoutSeconds -lt 1) { throw "$Label timeout must be at least one second." }
    Initialize-D10JobProcessInterop
    $resolvedExecutable = Resolve-D10BoundedExecutablePath -Executable $Executable
    $resolvedJobName = if ([string]::IsNullOrWhiteSpace($JobName)) { New-D10BoundedJobName } else { $JobName }
    $argumentLine = (@($Arguments | ForEach-Object { ConvertTo-D10WindowsProcessArgument ([string]$_) }) -join ' ')
    $commandLine = ((ConvertTo-D10WindowsProcessArgument $resolvedExecutable) + ' ' + $argumentLine).Trim()
    $result = [D10MotionControl.Native.JobProcessRunner]::Run($resolvedExecutable,$commandLine,$WorkingDirectory,$TimeoutSeconds * 1000,0,$false,$resolvedJobName)
    if (-not [bool]$result.JobDrained) { throw "$Label process job did not drain after termination." }
    if ([bool]$result.TimedOut) { throw "$Label exceeded its ${TimeoutSeconds}s deadline; the Job Object was terminated and drained." }
    $output = (@([string]$result.StdOut,[string]$result.StdErr) | Where-Object { -not [string]::IsNullOrEmpty($_) }) -join [Environment]::NewLine
    $wrapped = [pscustomobject]@{
        ExitCode = [int]$result.ExitCode
        StdOut = [string]$result.StdOut
        StdErr = [string]$result.StdErr
        Output = $output
        TimedOut = $false
        JobName = $resolvedJobName
    }
    if ([int]$wrapped.ExitCode -notin $AllowedExitCodes) {
        throw "$Label failed with exit code $($wrapped.ExitCode).`n$($wrapped.Output)"
    }
    return $wrapped
}

function Invoke-D10BoundedInteractiveProcess {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Executable,
        [string[]]$Arguments = @(),
        [int]$TimeoutSeconds = 900,
        [int]$DescendantDrainSeconds = 60,
        [string]$WorkingDirectory = '',
        [string]$Label = 'interactive external process',
        [string]$JobName = ''
    )
    if ($TimeoutSeconds -lt 1) { throw "$Label timeout must be at least one second." }
    if ($DescendantDrainSeconds -lt 0) { throw "$Label descendant drain timeout must not be negative." }
    Initialize-D10JobProcessInterop
    $resolvedExecutable = Resolve-D10BoundedExecutablePath -Executable $Executable
    $resolvedJobName = if ([string]::IsNullOrWhiteSpace($JobName)) { New-D10BoundedJobName } else { $JobName }
    $argumentLine = (@($Arguments | ForEach-Object { ConvertTo-D10WindowsProcessArgument ([string]$_) }) -join ' ')
    $commandLine = ((ConvertTo-D10WindowsProcessArgument $resolvedExecutable) + ' ' + $argumentLine).Trim()
    $result = [D10MotionControl.Native.JobProcessRunner]::Run($resolvedExecutable,$commandLine,$WorkingDirectory,$TimeoutSeconds * 1000,$DescendantDrainSeconds * 1000,$true,$resolvedJobName)
    if (-not [bool]$result.JobDrained) { throw "$Label root exited but its contained descendants did not drain; the Job Object was forcibly terminated." }
    if ([bool]$result.TimedOut) { throw "$Label exceeded its ${TimeoutSeconds}s deadline; the Job Object was terminated and drained." }
    return [pscustomobject]@{ ExitCode=[int]$result.ExitCode; TimedOut=$false; JobName=$resolvedJobName }
}
