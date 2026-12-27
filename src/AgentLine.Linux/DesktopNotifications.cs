using Tmds.DBus.Protocol;

namespace AgentLine;

/// <summary>
/// Desktop notifications through the freedesktop service (org.freedesktop.Notifications on the
/// session bus; xfce4-notifyd here). Each one carries a default action, so clicking it runs the
/// notification's own onClick (bring the session's window to the front). Its label, "Show", is
/// what services that draw actions as buttons show: xfce4-notifyd 0.9 does, and runs it only
/// from that button (a click on the text just dismisses the notification). Sound follows the
/// setting, by the spec's hints. Nothing is sent when there is no bus or no service.
/// </summary>
public sealed class DesktopNotifications : IDisposable
{
    private const string Service = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";

    private DBusConnection? _connection;
    private readonly Dictionary<uint, Action> _clicks = new();
    private readonly object _lock = new();

    private async Task<DBusConnection?> ConnectAsync()
    {
        if (_connection != null)
            return _connection;
        if (DBusAddress.Session is not string address)
            return null;
        var connection = new DBusConnection(address);
        try
        {
            await connection.ConnectAsync();
            // Clicks: ActionInvoked(id, action). Closed ones are forgotten.
            await connection.WatchSignalAsync(Service, ObjectPath, Service, "ActionInvoked",
                (Message m, object? _) => { Reader r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadString()); },
                (Notification<(uint Id, string Action)> n) =>
                {
                    if (!n.HasValue)
                        return;
                    Action? click = null;
                    lock (_lock)
                    {
                        if (_clicks.Remove(n.Value.Id, out Action? a))
                            click = a;
                    }
                    click?.Invoke();
                }, ObserverFlags.None, emitOnCapturedContext: false);
            await connection.WatchSignalAsync(Service, ObjectPath, Service, "NotificationClosed",
                (Message m, object? _) => m.GetBodyReader().ReadUInt32(),
                (Notification<uint> n) =>
                {
                    if (n.HasValue)
                        lock (_lock) _clicks.Remove(n.Value);
                }, ObserverFlags.None, emitOnCapturedContext: false);
        }
        catch
        {
            connection.Dispose();   // half set up: don't keep its socket open
            throw;
        }
        _connection = connection;
        return connection;
    }

    /// <summary>Shows a notification. False when it couldn't be shown.</summary>
    public async Task<bool> ShowAsync(string title, string text, string iconPath, bool sound, Action? onClick)
    {
        try
        {
            DBusConnection? connection = await ConnectAsync();
            if (connection == null)
                return false;
            string body = Body(text, await CapabilitiesAsync(connection));
            MessageBuffer message;
            using (MessageWriter writer = connection.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Service,
                    member: "Notify", signature: "susssasa{sv}i");
                writer.WriteString("AgentLine");   // app name
                writer.WriteUInt32(0);             // a new one, replacing none
                writer.WriteString(iconPath);
                writer.WriteString(title);
                writer.WriteString(body);
                writer.WriteArray(onClick != null ? new[] { "default", "Show" } : Array.Empty<string>());
                ArrayStart hints = writer.WriteDictionaryStart();
                writer.WriteDictionaryEntryStart();
                writer.WriteString(sound ? "sound-name" : "suppress-sound");
                if (sound) writer.WriteVariantString("message-new-instant");
                else writer.WriteVariantBool(true);
                writer.WriteDictionaryEntryStart();
                writer.WriteString("desktop-entry");
                writer.WriteVariantString("agentline");
                writer.WriteDictionaryEnd(hints);
                writer.WriteInt32(-1);             // the service's own timeout
                message = writer.CreateMessage();
            }
            uint id = await connection.CallMethodAsync(message, (Message m, object? _) => m.GetBodyReader().ReadUInt32());
            if (onClick != null)
                lock (_lock) _clicks[id] = onClick;
            return true;
        }
        catch (Exception ex) when (ex is DBusErrorReplyException or DBusConnectionException or DBusConnectFailedException or IOException
                                       or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            ErrorLog.Write("Showing a notification", ex);
            // The bus connection itself broke (not just an error answer): drop it, so the next
            // notification connects again rather than failing until AgentLine restarts.
            if (ex is not DBusErrorReplyException)
            {
                _connection?.Dispose();
                _connection = null;
            }
            return false;
        }
    }

    // What the service can do. Asked each time: another one may have taken over since.
    private static async Task<string[]> CapabilitiesAsync(DBusConnection connection)
    {
        MessageBuffer message;
        using (MessageWriter writer = connection.GetMessageWriter())
        {
            writer.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Service, member: "GetCapabilities");
            message = writer.CreateMessage();
        }
        return await connection.CallMethodAsync(message, (Message m, object? _) => m.GetBodyReader().ReadArrayOfString());
    }

    /// <summary>
    /// The body as the service needs it. One with body-markup reads the body as markup, so the
    /// characters that are special there are escaped (a command or a file name can hold them);
    /// one without shows it as it is. The title is always plain text (the spec's summary).
    /// </summary>
    public static string Body(string text, IEnumerable<string> capabilities) =>
        capabilities.Contains("body-markup")
            ? text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            : text;

    public void Dispose() => _connection?.Dispose();
}
