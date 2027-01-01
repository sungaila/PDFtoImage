using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal sealed class MemorySampler : IDisposable
{
    private const int IntervalMs = 50;
    private readonly Process process = Process.GetCurrentProcess();
    private readonly string hostName;
    private readonly DateTime hostStartTime;
    private readonly ManualResetEvent stop = new(false);
    private readonly Thread thread;
    private readonly bool includeWorkers;
    private Exception? error;
    private long peakBytes;
    public long LastBytes { get; private set; }
    private int peakWorkers;
    private int samples;

    public MemorySampler(bool includeWorkers)
    {
        this.includeWorkers = includeWorkers;
        hostName = process.ProcessName;
        hostStartTime = process.StartTime;
        thread = new Thread(SampleLoop) { IsBackground = true };
        thread.Start();
    }

    public void Stop()
    {
        stop.Set();
        thread.Join();
    }

    public string Finish()
    {
        Stop();
        if (error != null) throw new InvalidOperationException("Memory sampling failed.", error);
        if (includeWorkers && peakWorkers == 0) throw new InvalidOperationException("No Parallel workers were observed.");
        return FormattableString.Invariant($"memory {peakBytes} {peakWorkers} {samples} {IntervalMs}");
    }

    private void SampleLoop()
    {
        try
        {
            do { Sample(); } while (!stop.WaitOne(IntervalMs));
            Sample(); // Short jobs may finish before the first polling interval elapses.
        }
        catch (Exception exception)
        {
            error = exception;
        }
    }

    private void Sample()
    {
        process.Refresh();
        var bytes = process.WorkingSet64;
        var workers = 0;
        if (includeWorkers)
        {
            foreach (var pid in ChildProcesses(process.Id))
            {
                try
                {
                    using var worker = Process.GetProcessById(pid);
                    // Parallel reuses the apphost or starts dotnet as a fallback.
                    // Exclude console helpers and stale parent IDs after PID reuse.
                    if (!IsWorker(worker)) continue;
                    bytes += worker.WorkingSet64;
                    workers++;
                }
                catch (ArgumentException) { } // Worker exited between discovery and sampling.
                catch (InvalidOperationException) { }
            }
        }
        LastBytes = bytes;
        peakBytes = Math.Max(peakBytes, bytes);
        peakWorkers = Math.Max(peakWorkers, workers);
        samples++;
    }

    private bool IsWorker(Process child)
    {
        var name = child.ProcessName;
        return (name.Equals(hostName, StringComparison.OrdinalIgnoreCase) || name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            && child.StartTime >= hostStartTime;
    }

    public void Dispose()
    {
        Stop();
        stop.Dispose();
        process.Dispose();
    }

    private static IEnumerable<int> ChildProcesses(int pid)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return WindowsChildren(pid);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return MacChildren(pid);
        return LinuxChildren(pid);
    }

    private static IEnumerable<int> WindowsChildren(int pid)
    {
        const uint snapshotProcesses = 2;
        using var snapshot = CreateToolhelp32Snapshot(snapshotProcesses, 0);
        if (snapshot.IsInvalid) throw new Win32Exception();
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!Process32First(snapshot, ref entry)) throw new Win32Exception();
        do
        {
            if (entry.ParentProcessId == pid) yield return entry.ProcessId;
        } while (Process32Next(snapshot, ref entry));
    }

    private static IEnumerable<int> MacChildren(int pid)
    {
        var pids = new int[16];
        var count = ProcListChildPids(pid, pids, pids.Length * sizeof(int));
        if (count < 0) throw new Win32Exception();
        return pids.Take(count).Where(id => id > 0);
    }

    private static IEnumerable<int> LinuxChildren(int pid)
    {
        var children = new HashSet<int>();
        foreach (var task in Directory.EnumerateDirectories($"/proc/{pid}/task"))
        {
            string content;
            try { content = File.ReadAllText(Path.Combine(task, "children")); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            foreach (var value in content.Split(' '))
                if (int.TryParse(value, out var child)) children.Add(child);
        }
        return children;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public int ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public int ParentProcessId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("/usr/lib/libproc.dylib", EntryPoint = "proc_listchildpids", SetLastError = true)]
    private static extern int ProcListChildPids(int pid, [Out] int[] pids, int bytes);
}
