using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace PcAgent;

/// <summary>Reads the notifications Windows is showing.</summary>
public static class Toasts
{
    public sealed record Note(uint Id, string App, string Title, string Body);
    static bool _asked;

    public static async Task<(string access, List<Note> notes)> Read()
    {
        var l = UserNotificationListener.Current;
        var status = _asked ? l.GetAccessStatus() : await l.RequestAccessAsync();
        _asked = true;
        if (status != UserNotificationListenerAccessStatus.Allowed)
        {
            _asked = false;
            return ("Windows is not letting me read notifications. Turn it on in Settings > Privacy & security > Notifications.", []);
        }
        var list = new List<Note>();
        foreach (var n in await l.GetNotificationsAsync(NotificationKinds.Toast))
        {
            string app = "";
            try { app = n.AppInfo.DisplayInfo.DisplayName; } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or NotImplementedException or NullReferenceException) { }
            var texts = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text).ToList() ?? [];
            if (texts.Count > 0) list.Add(new Note(n.Id, app, texts[0], string.Join("\n", texts.Skip(1))));
        }
        return ("on", list);
    }
}
