using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// Shared app-wide SignalR connection to /hubs/commands.
/// Any ReceiveCommand triggers <see cref="RefreshRequested"/> so Messenger, Cloud, and Notes can refresh.
/// </summary>
public sealed class SignalRService : IAsyncDisposable
{
    private HubConnection? _connection;
    private string _hubUrl = "";
    private Func<Task<string?>>? _accessTokenProvider;

    /// <summary>commandType, optional parameters object from CommandMessage.</summary>
    public event Action<string?, JsonElement?>? RefreshRequested;

    public bool IsConnected =>
        _connection?.State == HubConnectionState.Connected;

    public async Task ConnectAsync(string baseUrl, Func<Task<string?>> accessTokenProvider)
    {
        await DisconnectAsync();
        _hubUrl = $"{baseUrl.TrimEnd('/')}/hubs/commands";
        _accessTokenProvider = accessTokenProvider;

        _connection = new HubConnectionBuilder()
            .WithUrl(_hubUrl, options =>
            {
                options.AccessTokenProvider = () => accessTokenProvider();
            })
            .WithAutomaticReconnect()
            .Build();
        // Keepalive while iconic — default 15s/30s is tight if the process is EcoQoS-throttled
        // after SW_MINIMIZE (AT-UN-4 SIGNALR_LIVE_NO_HANDLER).
        _connection.KeepAliveInterval = TimeSpan.FromSeconds(10);
        _connection.ServerTimeout = TimeSpan.FromSeconds(60);

        // Server sends a CommandMessage object (not a raw string).
        _connection.On<JsonElement>("ReceiveCommand", OnReceiveCommand);
        _connection.Reconnected += async _ =>
        {
            try { await _connection.InvokeAsync("SubscribeToCommands"); }
            catch { /* ignore */ }
            RefreshRequested?.Invoke("reconnected", null);
        };

        try
        {
            await _connection.StartAsync();
            try { await _connection.InvokeAsync("SubscribeToCommands"); }
            catch { /* older servers may not expose the method */ }
        }
        catch
        {
            await DisconnectAsync();
        }
    }

    private void OnReceiveCommand(JsonElement payload)
    {
        string? commandType = null;
        JsonElement? parameters = null;
        try
        {
            // Own the payload before this handler returns — SignalR releases the invocation
            // buffer afterward, and MainWindow Dispatcher.InvokeAsync reads parameters later
            // (AT-UN-4: disposed JsonElement → missing senderId → fromOther=false → no toast).
            var owned = payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? payload
                : payload.Clone();
            if (owned.ValueKind == JsonValueKind.String)
                commandType = owned.GetString();
            else if (owned.ValueKind == JsonValueKind.Object)
            {
                if (owned.TryGetProperty("commandType", out var ct) ||
                    owned.TryGetProperty("CommandType", out ct))
                    commandType = ct.GetString();
                if (owned.TryGetProperty("parameters", out var p) ||
                    owned.TryGetProperty("Parameters", out p))
                    parameters = p.Clone();
            }
        }
        catch { /* treat as generic refresh */ }

        if (string.Equals(commandType, "message_sent", StringComparison.OrdinalIgnoreCase))
            MessengerRealtimeInbound.WriteReceiveMarker(commandType);

        RefreshRequested?.Invoke(commandType, parameters);
    }

    public async Task DisconnectAsync()
    {
        if (_connection == null) return;
        try
        {
            await _connection.StopAsync();
            await _connection.DisposeAsync();
        }
        catch { /* ignore */ }
        _connection = null;
    }

    public ValueTask DisposeAsync() => new(DisconnectAsync());
}
