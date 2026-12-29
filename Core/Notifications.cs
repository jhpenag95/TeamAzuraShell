using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using global::Windows.UI.Notifications;
using global::Windows.UI.Notifications.Management;

namespace AzuraShell.Core;

/// <summary>Una notificación de Windows, lista para mostrarse en el panel de Azura.</summary>
internal sealed record Note(uint Id, string App, string? Aumid, DateTimeOffset Time, string Title, string Body, ImageSource? Logo);

/// <summary>Lee y borra las notificaciones del centro de notificaciones de Windows.</summary>
internal static class Notifications
{
    static readonly Dictionary<string, ImageSource?> _logos = new();

    static async Task<UserNotificationListener?> Listener()
    {
        try
        {
            var l = UserNotificationListener.Current;
            if (l.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed) return l;
            return await l.RequestAccessAsync() == UserNotificationListenerAccessStatus.Allowed ? l : null;
        }
        catch { return null; }
    }

    /// <summary>Notificaciones actuales, de la más reciente a la más antigua (null si Windows no da acceso).</summary>
    public static async Task<List<Note>?> GetAsync()
    {
        var l = await Listener();
        if (l == null) return null;
        var list = new List<Note>();
        IReadOnlyList<UserNotification> all;
        try { all = await l.GetNotificationsAsync(NotificationKinds.Toast); }
        catch { return null; }
        foreach (var n in all)
        {
            try
            {
                string app = "", title = "", body = "";
                string? aumid = null;
                try { app = n.AppInfo.DisplayInfo.DisplayName; } catch { }
                try { aumid = n.AppInfo.AppUserModelId; } catch { }
                var binding = n.Notification.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                var texts = binding?.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new();
                if (texts.Count > 0) title = texts[0];
                if (texts.Count > 1) body = string.Join("\n", texts.Skip(1));
                list.Add(new Note(n.Id, app, aumid, n.CreationTime, title, body, await Logo(n, app)));
            }
            catch { }
        }
        return list.OrderByDescending(x => x.Time).ToList();
    }

    static async Task<ImageSource?> Logo(UserNotification n, string key)
    {
        if (_logos.TryGetValue(key, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var r = n.AppInfo.DisplayInfo.GetLogo(new global::Windows.Foundation.Size(48, 48));
            using var s = await r.OpenReadAsync();
            using var ms = new MemoryStream();
            await s.AsStreamForRead().CopyToAsync(ms);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 48; bi.StreamSource = ms; bi.EndInit();
            bi.Freeze();
            img = bi;
        }
        catch { }
        _logos[key] = img;
        return img;
    }

    public static async Task Remove(uint id)
    {
        var l = await Listener();
        try { l?.RemoveNotification(id); } catch { }
    }

    /// <summary>
    /// Borra todas. ClearNotifications no hace nada para programas de escritorio, así que se borra
    /// cada notificación por su id y además el historial de cada app que las envió.
    /// </summary>
    public static async Task ClearAll()
    {
        var l = await Listener();
        if (l == null) return;
        IReadOnlyList<UserNotification> all;
        try { all = await l.GetNotificationsAsync(NotificationKinds.Toast); }
        catch { return; }
        var apps = new HashSet<string>();
        foreach (var n in all)
        {
            try { l.RemoveNotification(n.Id); } catch { }
            try { if (n.AppInfo.AppUserModelId is { Length: > 0 } id) apps.Add(id); } catch { }
        }
        foreach (var id in apps)
        {
            try { ToastNotificationManager.History.Clear(id); } catch { }
        }
    }
}
