using System.Runtime.InteropServices;

namespace AgentLine;

#if AGENTLINE_LINUX
/// <summary>
/// Linux: whether a session's agent process (claude, codex...) is still running, from
/// /proc/&lt;pid&gt;/stat (readable by anyone; only the process's state and start time are read).
/// </summary>
public static class ProcessCheck
{
    /// <summary>
    /// False only when the process is certainly gone: no process with that id, it has ended
    /// (a zombie waiting for its parent), or the id now belongs to a newer process (Linux
    /// reuses ids too). When /proc can't say, it counts as running, as on Windows.
    /// </summary>
    public static bool IsRunning(int pid, DateTimeOffset startedAt)
    {
        switch (ReadStat(pid, out char state, out long startTicks))
        {
            case false: return false;   // no such process
            case null: return true;     // /proc can't say
        }
        if (state is 'Z' or 'X')
            return false;
        if (StartTimeFromTicks(startTicks) is not DateTime started)
            return true;
        // The hook stores the exact value this works out; allow a hair, as on Windows. This
        // depends on the boot time, which moves when the clock is stepped, so it's only for
        // files that lack agent_start_ticks and agent_boot_id (from before the hook wrote them).
        return Math.Abs((started - startedAt.UtcDateTime).TotalMilliseconds) < 1;
    }

    /// <summary>
    /// The same, from the process's start in clock ticks after boot and the id of that boot
    /// (agent_start_ticks, agent_boot_id). Both stay the same when the clock is stepped, so
    /// they're compared exactly. A process from another boot is certainly gone.
    /// </summary>
    public static bool IsRunning(int pid, long startTicks, string bootId)
    {
        if (BootId() is string current && current != bootId)
            return false;   // rebooted since
        switch (ReadStat(pid, out char state, out long ticks))
        {
            case false: return false;
            case null: return true;
        }
        return state is not ('Z' or 'X') && ticks == startTicks;
    }

    /// <summary>This boot's id (/proc/sys/kernel/random/boot_id), or null if it can't be read.</summary>
    public static string? BootId()
    {
        try
        {
            return File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim() is { Length: > 0 } id ? id : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A process's start in clock ticks after boot, or null when there is no such process.</summary>
    public static long? StartTicks(int pid) =>
        ReadStat(pid, out _, out long ticks) == true ? ticks : null;

    // True with the process's state and start ticks; false when there's no such process; null
    // when /proc can't say (or the line can't be read).
    private static bool? ReadStat(int pid, out char state, out long startTicks)
    {
        state = '?';
        startTicks = 0;
        string stat;
        try
        {
            stat = File.ReadAllText($"/proc/{pid}/stat");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return TryParseStat(stat, out state, out startTicks) ? true : null;
    }

    /// <summary>
    /// A process's start time as the hook writes it in agent_started_at
    /// ("2026-12-03T11:58:02.1200000Z"), or null when there is no such process.
    /// </summary>
    public static string? StartTimeText(int pid)
    {
        try
        {
            if (TryParseStat(File.ReadAllText($"/proc/{pid}/stat"), out _, out long ticks)
                && StartTimeFromTicks(ticks) is DateTime started)
                return started.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    // "pid (comm) state ppid ... starttime ...": the name can hold spaces and brackets, so the
    // fields after it are counted from the last ')'. fields[0] is field 3 (state), so field 22
    // (starttime, in clock ticks after boot) is fields[19].
    private static bool TryParseStat(string stat, out char state, out long startTicks)
    {
        state = '?';
        startTicks = 0;
        int close = stat.LastIndexOf(')');
        if (close < 0)
            return false;
        string[] fields = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 20 || fields[0].Length == 0 || !long.TryParse(fields[19], out startTicks))
            return false;
        state = fields[0][0];
        return true;
    }

    // Exactly the hook's formula (hooks/AgentLineHook.cs, TryStartTimeFromTicks), so the two
    // always agree to the 100 ns: boot time ("btime" in /proc/stat, whole seconds since 1970,
    // UTC) + ticks / CLK_TCK.
    private static long _bootTimeSeconds = -1;
    private static long _clockTicksPerSecond;

    private static DateTime? StartTimeFromTicks(long startTicks)
    {
        if (_bootTimeSeconds < 0)
        {
            _bootTimeSeconds = 0;
            try
            {
                foreach (string line in File.ReadLines("/proc/stat"))
                {
                    if (!line.StartsWith("btime ", StringComparison.Ordinal))
                        continue;
                    long.TryParse(line.AsSpan(6).Trim(), out _bootTimeSeconds);
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            try { _clockTicksPerSecond = sysconf(SC_CLK_TCK); }
            catch (Exception) { _clockTicksPerSecond = 0; }   // libc not found: the usual value
            if (_clockTicksPerSecond <= 0)
                _clockTicksPerSecond = 100;
        }
        if (_bootTimeSeconds <= 0 || startTicks < 0)
            return null;
        return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            .AddTicks(_bootTimeSeconds * TimeSpan.TicksPerSecond + startTicks * TimeSpan.TicksPerSecond / _clockTicksPerSecond);
    }

    private const int SC_CLK_TCK = 2;

    [DllImport("libc", EntryPoint = "sysconf")]
    private static extern long sysconf(int name);
}
#else
/// <summary>
/// Asks Windows whether a session's agent process (Claude Code, Codex, Antigravity) is still running. Only looks up the
/// process by id and reads its start time and exit status; nothing else about it.
/// </summary>
public static class ProcessCheck
{
    /// <summary>
    /// False only when the process is certainly gone: no process with that id, it has exited,
    /// or the id now belongs to a newer process (Windows reuses ids). When Windows won't say
    /// (e.g. access denied), it counts as running, so a live session is never thrown away.
    /// </summary>
    public static bool IsRunning(int pid, DateTimeOffset startedAt)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
        {
            // "Invalid parameter" is Windows' answer for an id no process has.
            return Marshal.GetLastWin32Error() != ERROR_INVALID_PARAMETER;
        }

        try
        {
            // A process that has ended can still be opened while anyone holds a handle to it.
            if (GetExitCodeProcess(handle, out uint exitCode) && exitCode != STILL_ACTIVE)
                return false;

            if (!GetProcessTimes(handle, out long created, out _, out _, out _))
                return true;

            // The hook stores the exact start time; allow a hair for rounding.
            DateTime started = DateTime.FromFileTimeUtc(created);
            return Math.Abs((started - startedAt.UtcDateTime).TotalMilliseconds) < 1;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ---- Win32 ----

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const uint STILL_ACTIVE = 259;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
#endif
