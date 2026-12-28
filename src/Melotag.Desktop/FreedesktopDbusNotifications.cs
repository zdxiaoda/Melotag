namespace Melotag.Desktop;

using Melotag.UI.Platform;
using Tmds.DBus.Protocol;

/// <summary>
/// Linux 非沙盒应用的桌面通知：直接调用 FreeDesktop 标准 D-Bus 接口
/// <c>org.freedesktop.Notifications</c>（GNOME Shell / KDE Plasma 均原生实现）。
/// 沙盒环境（Flatpak/Snap）改走 xdg-desktop-portal（由 Avalonia.Labs.Notifications 提供）。
/// </summary>
internal static class FreedesktopDbusNotifications
{
    private const string Destination = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";
    private const string Interface = "org.freedesktop.Notifications";

    private static readonly SemaphoreSlim ConnectGate = new(1, 1);
    private static DBusConnection? _connection;

    public static async Task<bool> TryShowAsync(string title, string message, PlatformNotificationSeverity severity)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            DBusConnection? connection;
            try
            {
                connection = await GetConnectionAsync().ConfigureAwait(false);
            }
            catch
            {
                return false;
            }
            if (connection is null) return false;

            try
            {
                await connection.CallMethodAsync(CreateNotifyMessage(connection, title, message, severity))
                    .ConfigureAwait(false);
                return true;
            }
            catch
            {
                // 连接可能已断开（会话重启等）：丢弃后重连重试一次。
                Interlocked.CompareExchange(ref _connection, null, connection);
                connection.Dispose();
            }
        }

        return false;
    }

    private static async Task<DBusConnection?> GetConnectionAsync()
    {
        var existing = Volatile.Read(ref _connection);
        if (existing is not null) return existing;

        await ConnectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            existing = Volatile.Read(ref _connection);
            if (existing is not null) return existing;

            var address = DBusAddress.Session;
            if (string.IsNullOrWhiteSpace(address)) return null;

            var connection = new DBusConnection(address);
            try
            {
                await connection.ConnectAsync().ConfigureAwait(false);
            }
            catch
            {
                connection.Dispose();
                return null;
            }

            Volatile.Write(ref _connection, connection);
            return connection;
        }
        finally
        {
            ConnectGate.Release();
        }
    }

    private static MessageBuffer CreateNotifyMessage(
        DBusConnection connection, string title, string message, PlatformNotificationSeverity severity)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: Destination,
            path: ObjectPath,
            @interface: Interface,
            signature: "susssasa{sv}i",
            member: "Notify");

        writer.WriteString("Melotag");
        writer.WriteUInt32(0);
        writer.WriteString("");
        writer.WriteString(title);
        writer.WriteString(message);
        writer.WriteArray(Array.Empty<string>());

        var hints = new Dictionary<string, VariantValue>
        {
            // urgency: 0=low, 1=normal, 2=critical。GNOME 对 0 会静默隐藏横幅。
            ["urgency"] = VariantValue.Byte(severity == PlatformNotificationSeverity.Error ? (byte)2 : (byte)1),
        };
        writer.WriteDictionary(hints);
        writer.WriteInt32(-1);
        return writer.CreateMessage();
    }
}
