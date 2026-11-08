using System.Diagnostics;
using System.Runtime.InteropServices;

// Nur aus System32 laden, damit eine neben die Exe gelegte DLL nicht zum Zug kommt.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace GifCreator.Core;

/// <summary>
/// Beendet zugeordnete Prozesse, sobald das Handle schließt, also spätestens mit der App.
/// ffmpeg ignoriert eine geschlossene Eingabe und nähme sonst nach einem Absturz unbemerkt weiter auf.
/// </summary>
public sealed class ChildProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint LimitKillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, ref ExtendedLimitInformation info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    private nint _job;

    /// <summary>Die Instanz der App. Sie wird nie freigegeben, das Handle schließt mit dem Prozess.</summary>
    public static ChildProcessJob Shared { get; } = new();

    public ChildProcessJob()
    {
        var job = CreateJobObjectW(0, null);
        if (job == 0)
            return;
        var info = new ExtendedLimitInformation { Basic = { LimitFlags = LimitKillOnJobClose } };
        if (SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
            _job = job;
        else
            CloseHandle(job);
    }

    /// <summary>Gibt false zurück, wenn der Prozess nicht gebunden werden konnte. Er läuft dann ohne diesen Schutz.</summary>
    public bool Add(Process process)
    {
        if (_job == 0)
            return false;
        try
        {
            return AssignProcessToJobObject(_job, process.Handle);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_job != 0)
            CloseHandle(_job);
        _job = 0;
    }
}
