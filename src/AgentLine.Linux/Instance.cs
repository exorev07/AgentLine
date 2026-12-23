using System.Net.Sockets;
using System.Text;

namespace AgentLine;

/// <summary>
/// One AgentLine per user, as on Windows: the running app listens on a Unix socket
/// ($XDG_RUNTIME_DIR/agentline/instance.sock), and a second start tells it to quit and takes
/// over. The commands use the same socket: `agentline flyout` asks the running app to open (or
/// close) its hover panel, `agentline settings` to show its settings, `agentline --exit` to quit.
/// Each message is one word and a newline; the app answers "ok".
/// </summary>
public static class Instance
{
    public static string SocketPath
    {
        get
        {
            string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } r && r.StartsWith('/')
                ? r : Path.Combine(Path.GetTempPath(), "agentline-" + Environment.UserName);
            return Path.Combine(runtime, "agentline", "instance.sock");
        }
    }

    /// <summary>Sends a command to the running app. False when none is running.</summary>
    public static bool Send(string command, int timeoutMs = 2000)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.SendTimeout = timeoutMs;
            socket.ReceiveTimeout = timeoutMs;
            socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
            socket.Send(Encoding.UTF8.GetBytes(command + "\n"));
            var buffer = new byte[16];
            int n = socket.Receive(buffer);
            return Encoding.UTF8.GetString(buffer, 0, n).StartsWith("ok", StringComparison.Ordinal);
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// Takes over as the running app: asks one already running to quit, waits for it, then
    /// listens. The handler runs on a background thread with each command received.
    /// </summary>
    public static IDisposable Listen(Action<string> onCommand)
    {
        if (Send("quit"))
        {
            for (int i = 0; i < 50 && Send("ping", 200); i++)
                Thread.Sleep(100);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(SocketPath)!);
        File.Delete(SocketPath);   // left by one that crashed
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen(8);
        var thread = new Thread(() =>
        {
            while (true)
            {
                Socket client;
                try { client = listener.Accept(); }
                catch (Exception) { return; }   // closed: the app is quitting
                using (client)
                {
                    try
                    {
                        client.ReceiveTimeout = 2000;
                        var buffer = new byte[256];
                        int n = client.Receive(buffer);
                        string command = Encoding.UTF8.GetString(buffer, 0, n).Trim();
                        client.Send(Encoding.UTF8.GetBytes("ok\n"));
                        if (command != "ping")
                            onCommand(command);
                    }
                    catch (SocketException)
                    {
                    }
                }
            }
        }) { IsBackground = true, Name = "AgentLine instance" };
        thread.Start();
        return new Closer(listener);
    }

    private sealed class Closer(Socket listener) : IDisposable
    {
        public void Dispose()
        {
            listener.Dispose();
            try { File.Delete(SocketPath); } catch (IOException) { }
        }
    }
}
