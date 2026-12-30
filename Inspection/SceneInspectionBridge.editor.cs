using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using mgcore.Rendering;

namespace mgcore.Inspection;

/// <summary>Optional scene inspection. Publish on the game thread; transport runs in the background.</summary>
internal sealed class SceneInspectionBridge : IDisposable
{
    public const string PipeEnvironmentVariable = "MG_INTERFACE_INSPECTION_PIPE";
    // Version 2: each debug window carries its own revision and a dynamic flag.
    public const int ProtocolVersion = 2;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<byte[]> _pending = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly Channel<byte[]> _catalogs = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    // Game-side selections; only the latest matters.
    private readonly Channel<byte[]> _selections = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false });
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false });
    private readonly Action? _loadWindows;
    private readonly Action<long, string, string>? _invokeButton;
    // Value controls: bool (checkbox), string (text), double (number) or int (select index).
    private readonly Action<long, string, string, object>? _setValue;
    internal static SceneInspectionBridge? Hosted { get; set; }
    private readonly Task _sender;
    private readonly TimeSpan _interval;
    private long _lastPublished;
    private long _sequence;
    private bool _disposed;
    private volatile bool _connected;
    public bool IsConnected => _connected;
    private readonly Action<Guid?> _announceSelection;

    public SceneInspectionBridge(string pipeName, TimeSpan? interval = null, Action? loadWindows = null, Action<long, string, string>? invokeButton = null, Action<long, string, string, object>? setValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        if (pipeName.IndexOfAny(['\\', '/']) >= 0)
            throw new ArgumentException("Supply a pipe name, not a path.", nameof(pipeName));
        _loadWindows = loadWindows;
        _invokeButton = invokeButton;
        _setValue = setValue;
        _interval = interval ?? TimeSpan.FromMilliseconds(100);
        if (_interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        _announceSelection = AnnounceSelection;
        EditorSelection.Announce = _announceSelection;
        _sender = Task.Run(() => SendAsync(pipeName));
    }

    // Tells the interface about a selection made by game code. Skipped while disconnected:
    // the interface clears its selection when it connects.
    private void AnnounceSelection(Guid? id)
    {
        if (!_connected) return;
        _selections.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = ProtocolVersion, type = "entitySelected", entityId = id
        }));
        _wake.Writer.TryWrite(true);
    }

    public static SceneInspectionBridge? FromEnvironment(Action? loadWindows = null, Action<long, string, string>? invokeButton = null, Action<long, string, string, object>? setValue = null)
    {
        var name = Environment.GetEnvironmentVariable(PipeEnvironmentVariable);
        return string.IsNullOrWhiteSpace(name) ? null : new SceneInspectionBridge(name, loadWindows: loadWindows, invokeButton: invokeButton, setValue: setValue);
    }

    internal void PublishWindows(DebugWindowCatalog catalog)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new {
            version = ProtocolVersion, type = "debugWindows", revision = catalog.Revision,
            windows = catalog.Windows, errors = catalog.Errors
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        if (bytes.Length >= 8 * 1024 * 1024)
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(new {
                version = ProtocolVersion, type = "debugWindows", revision = catalog.Revision,
                windows = Array.Empty<object>(), errors = new[] { "Window catalog exceeds 8 MiB." }
            });
        }
        _catalogs.Writer.TryWrite(bytes);
        _wake.Writer.TryWrite(true);
    }

    // Two component types sharing a key must not break inspection; the type name disambiguates.
    private static Dictionary<string, object> DescribeComponents(RenderEntity entity)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var component in entity.Components)
        {
            var type = component.GetType();
            var key = EntityComponentKeys.Of(type);
            result[result.ContainsKey(key) ? $"{key} ({type.FullName})" : key] = DescribeComponent(component);
        }
        return result;
    }

    // A component that cannot be serialized is reported in place, without breaking the snapshot.
    private static object DescribeComponent(object component)
    {
        // Same settings as saved files, so the inspector shows components as they are stored.
        try { return JsonSerializer.SerializeToElement(component, component.GetType(), mgcore.Serialization.MgJson.Options); }
        catch (Exception error) when (error is NotSupportedException or JsonException or InvalidOperationException)
        {
            return $"<not serializable: {error.Message}>";
        }
    }

    public void Publish(RenderScene scene)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(scene);
        if (!_connected) return;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastPublished != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastPublished, now) < _interval) return;
        scene.ValidateRoots();
        var entities = new List<object>();
        void Visit(RenderEntity entity, string pass)
        {
            entities.Add(new {
                id = entity.Id, parentId = entity.Parent?.Id, name = entity.DebugName, pass,
                position = new { x = entity.Position.X, y = entity.Position.Y },
                worldPosition = new { x = entity.WorldPosition.X, y = entity.WorldPosition.Y },
                color = new { r = entity.Color.R, g = entity.Color.G, b = entity.Color.B, a = entity.Color.A },
                sourceRectangle = entity.SourceRectangle is { } r ? new { x = r.X, y = r.Y, width = r.Width, height = r.Height } : null,
                origin = entity.Origin is { } o ? new { x = o.X, y = o.Y } : null,
                scale = new { x = entity.Scale.X, y = entity.Scale.Y },
                effects = (int)entity.Effects, layerDepth = entity.LayerDepth,
                texture = entity.Texture is { } t ? new { name = t.Name, width = t.Width, height = t.Height } : null,
                tags = new Dictionary<string, string>(entity.Tags),
                components = DescribeComponents(entity),
                children = entity.Children.Select(c => c.Id).ToArray()
            });
            foreach (var child in entity.Children) Visit(child, pass);
        }
        foreach (var root in scene.WorldRoots) Visit(root, "world");
        foreach (var root in scene.UIRoots) Visit(root, "ui");
        var m = scene.WorldTransform;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new {
            version = ProtocolVersion, type = "sceneSnapshot", sequence = ++_sequence,
            selectedEntityId = scene.GetInspectionSelection()?.Entity.Id,
            worldRoots = scene.WorldRoots.Select(e => e.Id).ToArray(), uiRoots = scene.UIRoots.Select(e => e.Id).ToArray(),
            worldTransform = new[] { m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44 }, entities
        });
        // Bound the wire frame to the receiver's limit (8 MiB including newline).
        if (bytes.Length >= 8 * 1024 * 1024) throw new InvalidOperationException("Scene snapshot exceeds 8 MiB.");
        _pending.Writer.TryWrite(bytes);
        _wake.Writer.TryWrite(true);
        _lastPublished = now;
    }

    private async Task SendAsync(string name)
    {
        var token = _stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
                _connected = true;
                var sending = WriteSnapshotsAsync(pipe, connection.Token);
                var receiving = ReadCommandsAsync(pipe, connection.Token);
                try
                {
                    await Task.WhenAny(sending, receiving);
                    connection.Cancel();
                    await Task.WhenAll(sending, receiving);
                }
                catch (IOException) { /* Disconnect must not stop the game. */ }
                catch (OperationCanceledException) when (connection.IsCancellationRequested) { }
                finally
                {
                    _connected = false;
                    EditorSelection.SetFromInterface(null);
                    while (_pending.Reader.TryRead(out _)) { }
                    while (_catalogs.Reader.TryRead(out _)) { }
                    while (_selections.Reader.TryRead(out _)) { }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) { _connected = false; }
        catch (UnauthorizedAccessException) { _connected = false; }
    }

    private async Task WriteSnapshotsAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        while (await _wake.Reader.WaitToReadAsync(token))
        {
            while (_wake.Reader.TryRead(out _)) { }
            // Catalogs and selections have separate slots so frequent scene frames cannot discard them.
            if (_selections.Reader.TryRead(out var selection)) await WriteFrameAsync(pipe, selection, token);
            if (_catalogs.Reader.TryRead(out var catalog)) await WriteFrameAsync(pipe, catalog, token);
            if (_pending.Reader.TryRead(out var scene)) await WriteFrameAsync(pipe, scene, token);
        }
    }

    private static async Task WriteFrameAsync(NamedPipeServerStream pipe, byte[] bytes, CancellationToken token)
    {
        await pipe.WriteAsync(bytes, token);
        await pipe.WriteAsync(new byte[] { 10 }, token);
        await pipe.FlushAsync(token);
    }
    private async Task ReadCommandsAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        var buffer = new byte[256];
        var frame = new List<byte>();
        int count;
        while ((count = await pipe.ReadAsync(buffer, token)) != 0)
        {
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] != 10)
                {
                    if (frame.Count >= 4096) throw new IOException("Inspection command exceeds 4 KiB.");
                    frame.Add(buffer[i]);
                    continue;
                }
                try
                {
                    using var document = JsonDocument.Parse(frame.ToArray());
                    HandleCommand(document.RootElement);
                }
                catch (JsonException) { /* Ignore malformed commands. */ }
                finally { frame.Clear(); }
            }
        }
    }
    // Malformed, unknown or other-version commands are ignored.
    private void HandleCommand(JsonElement command)
    {
        if (command.ValueKind != JsonValueKind.Object ||
            !command.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var v) || v != ProtocolVersion ||
            !command.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            return;
        switch (type.GetString())
        {
            case "selectEntity":
                if (!command.TryGetProperty("entityId", out var id)) return;
                if (id.ValueKind == JsonValueKind.Null) EditorSelection.SetFromInterface(null);
                else if (id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var entityId))
                    EditorSelection.SetFromInterface(entityId);
                return;
            case "loadDebugWindows":
                _loadWindows?.Invoke();
                return;
            case "invokeDebugButton":
                if (TryReadControl(command, out var r, out var w, out var c)) _invokeButton?.Invoke(r, w, c);
                return;
            case "setDebugCheckbox" or "setDebugText" or "setDebugNumber" or "setDebugSelect":
                if (TryReadControl(command, out r, out w, out c) && command.TryGetProperty("value", out var value) &&
                    ReadValue(type.GetString()!, value) is { } parsed)
                    _setValue?.Invoke(r, w, c, parsed);
                return;
        }
    }

    private static bool TryReadControl(JsonElement command, out long revision, out string windowId, out string controlId)
    {
        revision = 0;
        windowId = controlId = "";
        if (!command.TryGetProperty("revision", out var r) || r.ValueKind != JsonValueKind.Number ||
            !r.TryGetInt64(out revision) || revision < 0 ||
            !command.TryGetProperty("windowId", out var w) || w.ValueKind != JsonValueKind.String ||
            !command.TryGetProperty("controlId", out var c) || c.ValueKind != JsonValueKind.String)
            return false;
        windowId = w.GetString()!;
        controlId = c.GetString()!;
        return true;
    }

    private static object? ReadValue(string type, JsonElement value) => type switch
    {
        "setDebugCheckbox" when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        "setDebugText" when value.ValueKind == JsonValueKind.String => value.GetString(),
        "setDebugNumber" when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) &&
                              double.IsFinite(number) => number,
        "setDebugSelect" when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var index) => index,
        _ => null
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(EditorSelection.Announce, _announceSelection)) EditorSelection.Announce = null;
        _stop.Cancel();
        _pending.Writer.TryComplete();
        _catalogs.Writer.TryComplete();
        _selections.Writer.TryComplete();
        _wake.Writer.TryComplete();
        try { _sender.GetAwaiter().GetResult(); }
        finally { _stop.Dispose(); }
    }
}







