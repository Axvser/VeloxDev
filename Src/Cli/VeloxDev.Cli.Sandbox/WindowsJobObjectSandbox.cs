using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VeloxDev.Cli.Sandbox;

/// <summary>Windows Job Object backend: memory, CPU, process-count and kill-on-close.</summary>
public sealed class WindowsJobObjectSandbox : IWorkerSandbox
{
    /// <inheritdoc />
    public SandboxKind Kind => SandboxKind.WindowsJob;

    /// <inheritdoc />
    public Task<IWorkerSandboxProcess> StartAsync(WorkerStartRequest request, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The Windows Job Object backend requires Windows.");

        var process = WorkerProcessStarter.Start(request);
        var job = WindowsJob.TryCreate(request.Limits, process);
        return Task.FromResult<IWorkerSandboxProcess>(new WorkerSandboxProcess(
            process,
            Kind,
            request.ControlPort,
            job is null ? "native (job object unavailable; tree kill only)" : "native (Windows Job Object)",
            job is null ? null : () => { job.Dispose(); return ValueTask.CompletedTask; }));
    }
}

internal sealed class WindowsJob : IDisposable
{
    private IntPtr _handle;
    private bool _disposed;

    private WindowsJob(IntPtr handle) => _handle = handle;

    public static WindowsJob? TryCreate(ResourceLimits limits, Process process)
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle == IntPtr.Zero) return null;

        try
        {
            var extended = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            extended.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

            if (limits.MaxProcesses is { } processes and > 0)
            {
                extended.BasicLimitInformation.LimitFlags |= JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
                extended.BasicLimitInformation.ActiveProcessLimit = (uint)processes;
            }

            if (limits.MemoryMb is { } memoryMb and > 0)
            {
                UIntPtr bytes;
                checked { bytes = (UIntPtr)((ulong)memoryMb * 1024UL * 1024UL); }
                extended.BasicLimitInformation.LimitFlags |= JOB_OBJECT_LIMIT_PROCESS_MEMORY;
                extended.BasicLimitInformation.LimitFlags |= JOB_OBJECT_LIMIT_JOB_MEMORY;
                extended.ProcessMemoryLimit = bytes;
                extended.JobMemoryLimit = bytes;
            }

            var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(extended, buffer, fDeleteOld: false);
                if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, buffer, (uint)size))
                    return DisposeAndNull(handle);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            if (limits.CpuPercent is { } percent and > 0 and <= 100)
            {
                var cpu = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
                {
                    ControlFlags = JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP,
                    CpuRate = (uint)(percent * 100),
                };
                var cpuSize = Marshal.SizeOf<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>();
                var cpuBuffer = Marshal.AllocHGlobal(cpuSize);
                try
                {
                    Marshal.StructureToPtr(cpu, cpuBuffer, fDeleteOld: false);
                    SetInformationJobObject(handle, JobObjectCpuRateControlInformation, cpuBuffer, (uint)cpuSize);
                }
                finally
                {
                    Marshal.FreeHGlobal(cpuBuffer);
                }
            }

            if (!AssignProcessToJobObject(handle, process.Handle))
                return DisposeAndNull(handle);

            return new WindowsJob(handle);
        }
        catch
        {
            return DisposeAndNull(handle);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_handle != IntPtr.Zero)
        {
            // KILL_ON_JOB_CLOSE makes this the final guarantee that no worker child outlives the router.
            CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }

    private static WindowsJob? DisposeAndNull(IntPtr handle)
    {
        CloseHandle(handle);
        return null;
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const int JobObjectCpuRateControlInformation = 15;
    private const uint JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x00000008;
    private const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x00000100;
    private const uint JOB_OBJECT_LIMIT_JOB_MEMORY = 0x00000200;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const uint JOB_OBJECT_CPU_RATE_CONTROL_ENABLE = 0x1;
    private const uint JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP = 0x4;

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
    private struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
    {
        public uint ControlFlags;
        public uint CpuRate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
