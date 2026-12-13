using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

// ReSharper disable InconsistentNaming
namespace VpnHood.AppUi.SmokeTest;

// A program started suspended in a Windows job of its own, and resumed once it is in the job: every process it starts
// is in the job too, and none outlives the job's end, nor its handle's close at this process's crash. No process
// outside it is touched
internal sealed class JobProcess : IDisposable
{
    private const uint CreateSuspended = 0x4;
    private const int JobObjectBasicAccountingInformation = 1;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private IntPtr _job;

    public Process Process { get; }

    private JobProcess(IntPtr job, Process process)
    {
        _job = job;
        Process = process;
    }

    public static JobProcess Start(string executablePath, IReadOnlyList<string> arguments)
    {
        var job = CreateKillOnCloseJob();
        try {
            var startupInfo = new StartupInfo { Cb = Marshal.SizeOf<StartupInfo>() };
            // a buffer of its own, which CreateProcess may write to
            var commandLine = new StringBuilder(BuildCommandLine(executablePath, arguments));
            if (!CreateProcess(executablePath, commandLine, IntPtr.Zero, IntPtr.Zero,
                    inheritHandles: false, CreateSuspended, IntPtr.Zero, null, ref startupInfo,
                    out var processInformation))
                throw new Win32Exception();

            try {
                // in the job before its first instruction; one the job refuses never runs
                if (!AssignProcessToJobObject(job, processInformation.Process)) {
                    var error = new Win32Exception();
                    TerminateProcess(processInformation.Process, 1);
                    throw error;
                }

                // its handle opened while the process cannot end, so the id is still its own
                var process = Process.GetProcessById(processInformation.ProcessId);
                _ = process.Handle;
                if (ResumeThread(processInformation.Thread) == uint.MaxValue)
                    throw new Win32Exception();

                return new JobProcess(job, process);
            }
            finally {
                CloseHandle(processInformation.Thread);
                CloseHandle(processInformation.Process);
            }
        }
        catch {
            CloseHandle(job);
            throw;
        }
    }

    // whether a process of the job still runs
    public bool IsRunning {
        get {
            var job = _job;
            return job != IntPtr.Zero && GetActiveProcessCount(job) > 0;
        }
    }

    // Ends every process in the job and waits, up to the timeout, until none is left. Returns whether none is
    public async Task<bool> TerminateAll(TimeSpan timeout)
    {
        var job = _job;
        if (job == IntPtr.Zero || !TerminateJobObject(job, 1))
            return false;

        var stopwatch = Stopwatch.StartNew();
        while (GetActiveProcessCount(job) > 0) {
            if (stopwatch.Elapsed > timeout)
                return false;

            await Task.Delay(50, CancellationToken.None);
        }

        return true;
    }

    private static int GetActiveProcessCount(IntPtr job)
    {
        if (!QueryInformationJobObject(job, JobObjectBasicAccountingInformation, out var info,
                (uint)Marshal.SizeOf<BasicAccountingInformation>(), IntPtr.Zero))
            throw new Win32Exception();

        return (int)info.ActiveProcesses;
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
            throw new Win32Exception();

        var info = new ExtendedLimitInformation {
            BasicLimitInformation = new BasicLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose }
        };

        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info,
                (uint)Marshal.SizeOf<ExtendedLimitInformation>())) {
            var error = new Win32Exception();
            CloseHandle(job);
            throw error;
        }

        return job;
    }

    // the program and its arguments as Windows splits a command line: quoted where they need it
    private static string BuildCommandLine(string executablePath, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        AppendArgument(builder, executablePath);
        foreach (var argument in arguments)
            AppendArgument(builder, argument);

        return builder.ToString();
    }

    private static void AppendArgument(StringBuilder builder, string argument)
    {
        if (builder.Length != 0)
            builder.Append(' ');

        if (argument.Length != 0 && argument.IndexOfAny([' ', '\t', '"']) < 0) {
            builder.Append(argument);
            return;
        }

        builder.Append('"');
        var backslashCount = 0;
        foreach (var c in argument) {
            if (c == '\\') {
                backslashCount++;
                continue;
            }

            builder.Append('\\', c == '"' ? backslashCount * 2 + 1 : backslashCount).Append(c);
            backslashCount = 0;
        }

        builder.Append('\\', backslashCount * 2).Append('"');
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimitInformation info,
        uint infoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(IntPtr job, int infoClass,
        out BasicAccountingInformation info, uint infoLength, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string applicationName, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags, IntPtr environment, string? currentDirectory, ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    // The job's close ends whatever is left in it, so a Dispose that comes first, as after a failed start, leaves
    // nothing either
    public void Dispose()
    {
        var job = Interlocked.Exchange(ref _job, IntPtr.Zero);
        if (job != IntPtr.Zero)
            CloseHandle(job);

        Process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Cb;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public IntPtr Reserved2;
        public IntPtr StdInput;
        public IntPtr StdOutput;
        public IntPtr StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccountingInformation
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

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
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
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}
