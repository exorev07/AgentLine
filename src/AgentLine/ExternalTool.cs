using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AgentLine;

/// <summary>
/// Runs another program's command line tool (herdr's, Orca's) and reads its JSON answer.
/// Used only off the UI thread, from click-to-focus and notifications.
/// </summary>
public static class ExternalTool
{
    /// <summary>
    /// Runs the program with the arguments and returns its JSON answer, or null if it failed
    /// (exit code other than 0), took longer than timeoutMs or didn't answer in JSON.
    /// Environment variables starting with dropEnvPrefix are left out: AgentLine started from
    /// inside the tool's own terminal inherits values that point the tool at that terminal.
    /// </summary>
    public static JsonDocument? RunJson(string exe, string[] args, string dropEnvPrefix, int timeoutMs)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            // Its own (empty) input too: the inherited one can be a dead handle. To read a
            // session's console title, TerminalWindow borrows that console for a moment, and
            // afterwards AgentLine's standard input still names the console it has left; some
            // tools (Orca's CLI) then refuse to start ("The handle is invalid").
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        // ArgumentList quotes each argument itself; nothing goes through a shell.
        foreach (string a in args)
            start.ArgumentList.Add(a);
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith(dropEnvPrefix, StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(key);

        try
        {
            using Process? p = Process.Start(start);
            if (p == null)
                return null;
            p.StandardInput.Close();
            // Read both streams while waiting, so a full pipe can't stall the tool.
            Task<string> output = p.StandardOutput.ReadToEndAsync();
            Task<string> errors = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return null;
            }
            if (p.ExitCode != 0)
                return null;
            // The output ends only when every process holding the pipe has closed it: one the
            // tool left running (a server it started) would make this wait forever.
            if (!output.Wait(timeoutMs))
                return null;
            return JsonDocument.Parse(output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
