using System.Runtime.InteropServices;
using Microsoft.Toolkit.Uwp.Notifications;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// UN1 Windows OS toast for inbound messenger (AppNotification / ToastNotificationManager-compatible).
/// Sound-only is not enough for cycle-1 acceptance.
/// Unpackaged PF installs need a stable AUMID matching the Start Menu shortcut or History stays empty.
/// </summary>
public static class MessengerToastNotifier
{
    public const string ArgAction = "action";
    public const string ArgConversationId = "conversationId";
    public const string ArgIsGroup = "isGroup";
    public const string ActionOpenChat = "openChat";
    public const string ToastGroup = "messenger";

    /// <summary>
    /// Stable AppUserModelID — must match installer Start Menu shortcut AppUserModelID
    /// and <see cref="EnsureRegistered"/> SetCurrentProcessExplicitAppUserModelID.
    /// </summary>
    public const string AppUserModelId = "ProtoLink.Communicator.Windows";

    private static int _registered;

    /// <summary>Raised on toast tap — conversation id + isGroup (CHATS1 XOR).</summary>
    public static event Action<Guid, bool>? OpenConversationRequested;

    /// <summary>Offline/probe: last Show attempt outcome (null = never attempted).</summary>
    public static bool? LastShowSucceeded { get; private set; }

    public static void EnsureRegistered()
    {
        TrySetProcessAppUserModelId(AppUserModelId);
        if (Interlocked.Exchange(ref _registered, 1) == 1) return;
        try
        {
            ToastNotificationManagerCompat.OnActivated += OnActivated;
        }
        catch
        {
            Interlocked.Exchange(ref _registered, 0);
        }
    }

    /// <summary>Drop activation handler on app exit so toast COM does not keep the process alive.</summary>
    public static void Unregister()
    {
        if (Interlocked.Exchange(ref _registered, 0) == 0) return;
        try
        {
            ToastNotificationManagerCompat.OnActivated -= OnActivated;
        }
        catch
        {
            /* ignore teardown races */
        }
    }

    public static void Show(Guid conversationId, bool isGroup, string title, string? body)
    {
        if (conversationId == Guid.Empty)
        {
            LastShowSucceeded = false;
            return;
        }

        EnsureRegistered();
        var preview = string.IsNullOrWhiteSpace(body) ? "New message" : Truncate(body.Trim(), 180);
        var heading = string.IsNullOrWhiteSpace(title) ? "ProtoLink" : title.Trim();
        // AT-UN-4: write marker before Toolkit Show — Focus Assist / AUMID failures must not
        // leave toast-last-show.txt missing when the Show path was entered (TOAST_SHOW_NO_MARKER).
        WriteLastShowMarker(conversationId, isGroup, heading, preview);
        try
        {
            new ToastContentBuilder()
                .AddArgument(ArgAction, ActionOpenChat)
                .AddArgument(ArgConversationId, conversationId.ToString("D"))
                .AddArgument(ArgIsGroup, isGroup ? "1" : "0")
                .AddText(heading)
                .AddText(preview)
                .Show(toast =>
                {
                    toast.Tag = TagFor(conversationId);
                    toast.Group = ToastGroup;
                });
            LastShowSucceeded = true;
        }
        catch
        {
            LastShowSucceeded = false;
            /* non-fatal — toast must never break inbound handling; marker already written */
        }
    }

    public static void Cancel(Guid conversationId)
    {
        if (conversationId == Guid.Empty) return;
        try
        {
            ToastNotificationManagerCompat.History.Remove(TagFor(conversationId), ToastGroup);
        }
        catch
        {
            /* ignore */
        }
    }

    public static string TagFor(Guid conversationId) => conversationId.ToString("N");

    public static bool TryParseActivation(string? argument, out Guid conversationId, out bool isGroup)
    {
        conversationId = Guid.Empty;
        isGroup = false;
        if (string.IsNullOrWhiteSpace(argument)) return false;
        try
        {
            var args = ToastArguments.Parse(argument);
            if (!args.TryGetValue(ArgAction, out var action)
                || !string.Equals(action, ActionOpenChat, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!args.TryGetValue(ArgConversationId, out var idRaw)
                || !Guid.TryParse(idRaw, out conversationId)
                || conversationId == Guid.Empty)
                return false;
            isGroup = args.TryGetValue(ArgIsGroup, out var g) && g == "1";
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void OnActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        if (!TryParseActivation(e.Argument, out var id, out var isGroup)) return;
        OpenConversationRequested?.Invoke(id, isGroup);
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..(max - 1)] + "…";

    /// <summary>
    /// AT-UN-4 evidence: durable last-show marker under LocalAppData so tester can prove Show ran
    /// even when Focus Assist hides the popup (History alone can be empty without matching AUMID).
    /// </summary>
    private static void WriteLastShowMarker(Guid conversationId, bool isGroup, string title, string preview)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ProtoLinkCommunicator");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "toast-last-show.txt");
            System.IO.File.WriteAllText(
                path,
                $"utc={DateTime.UtcNow:O}\r\n"
                + $"aumid={AppUserModelId}\r\n"
                + $"conversationId={conversationId:D}\r\n"
                + $"isGroup={(isGroup ? 1 : 0)}\r\n"
                + $"title={title}\r\n"
                + $"body={preview}\r\n");
        }
        catch
        {
            /* ignore marker I/O */
        }
    }

    private static void TrySetProcessAppUserModelId(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return;
        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(aumid);
        }
        catch
        {
            /* ignore — Show may still work via Toolkit shortcut */
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);
}
