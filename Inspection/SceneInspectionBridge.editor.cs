using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using mgcore.Rendering;

namespace mgcore.Inspection;

/// <summary>Optional scene inspection. Publish on the game thread; transport runs in the background.</summary>
internal sealed class SceneInspectionBridge : IDisposable
{
    public const string PipeEnvironmentVariable = "MG_INTERFACE_INSPECTION_PIPE";
    public const int ProtocolVersion = 1;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<byte[]> _pending = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly Channel<byte[]> _catalogs = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false });
    private readonly Action? _loadWindows;
    private readonly Action<long, string, string>? _invokeButton;
    private readonly Action<long, string, string, bool>? _setCheckbox;
    internal static SceneInspectionBridge? Hosted { get; set; }
    private readonly Task _sender;
    private readonly TimeSpan _interval;
    private long _lastPublished;
    private long _sequence;
    private bool _disposed;
    private volatile bool _connected;
    public bool IsConnected => _connected;
    private readonly object _selectionLock = new();
    private Guid? _selectedEntityId;
    internal Guid? SelectedEntityId { get { lock (_selectionLock) return _selectedEntityId; } }

    public SceneInspectionBridge(string pipeName, TimeSpan? interval = null, Action? loadWindows = null, Action<long, string, string>? invokeButton = null, Action<long, string, string, bool>? setCheckbox = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        if (pipeName.IndexOfAny(['\\', '/']) >= 0)
            throw new ArgumentException("Supply a pipe name, not a path.", nameof(pipeName));
        _loadWindows = loadWindows;
        _invokeButton = invokeButton;
        _setCheckbox = setCheckbox;
        _interval = interval ?? TimeSpan.FromMilliseconds(100);
        if (_interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        _sender = Task.Run(() => SendAsync(pipeName));
    }

    public static SceneInspectionBridge? FromEnvironment(Action? loadWindows = null, Action<long, string, string>? invokeButton = null, Action<long, string, string, bool>? setCheckbox = null)
    {
        var name = Environment.GetEnvironmentVariable(PipeEnvironmentVariable);
        return string.IsNullOrWhiteSpace(name) ? null : new SceneInspectionBridge(name, loadWindows: loadWindows, invokeButton: invokeButton, setCheckbox: setCheckbox);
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

    // Fields are included so XNA vectors serialize; enums read as names in the inspector.
    private static readonly JsonSerializerOptions ComponentJson = new()
    {
        IncludeFields = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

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
        try { return JsonSerializer.SerializeToElement(component, component.GetType(), ComponentJson); }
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
                    lock (_selectionLock) _selectedEntityId = null;
                    while (_pending.Reader.TryRead(out _)) { }
                    while (_catalogs.Reader.TryRead(out _)) { }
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
            // Catalogs have a separate slot so frequent scene frames cannot discard a response.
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
                    var command = document.RootElement;
                    if (command.ValueKind == JsonValueKind.Object &&
                        command.TryGetProperty("version", out var checkVersion) && checkVersion.ValueKind == JsonValueKind.Number && checkVersion.TryGetInt32(out var cv) && cv == ProtocolVersion &&
                        command.TryGetProperty("type", out var checkType) && checkType.ValueKind == JsonValueKind.String && checkType.GetString() == "setDebugCheckbox" &&
                        command.TryGetProperty("revision", out var checkRevision) && checkRevision.ValueKind == JsonValueKind.Number && checkRevision.TryGetInt64(out var cr) && cr >= 0 &&
                        command.TryGetProperty("windowId", out var checkWindow) && checkWindow.ValueKind == JsonValueKind.String &&
                        command.TryGetProperty("controlId", out var checkControl) && checkControl.ValueKind == JsonValueKind.String &&
                        command.TryGetProperty("value", out var checkValue) && checkValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        _setCheckbox?.Invoke(cr, checkWindow.GetString()!, checkControl.GetString()!, checkValue.GetBoolean());
                    if (command.ValueKind == JsonValueKind.Object &&
                        command.TryGetProperty("version", out var buttonVersion) && buttonVersion.ValueKind == JsonValueKind.Number && buttonVersion.TryGetInt32(out var bv) && bv == ProtocolVersion &&
                        command.TryGetProperty("type", out var buttonType) && buttonType.ValueKind == JsonValueKind.String && buttonType.GetString() == "invokeDebugButton" &&
                        command.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var r) && r >= 0 &&
                        command.TryGetProperty("windowId", out var windowId) && windowId.ValueKind == JsonValueKind.String &&
                        command.TryGetProperty("controlId", out var controlId) && controlId.ValueKind == JsonValueKind.String)
                        _invokeButton?.Invoke(r, windowId.GetString()!, controlId.GetString()!);
                    if (command.ValueKind == JsonValueKind.Object &&
                        command.TryGetProperty("version", out var loadVersion) && loadVersion.ValueKind == JsonValueKind.Number && loadVersion.TryGetInt32(out var rv) && rv == ProtocolVersion &&
                        command.TryGetProperty("type", out var loadType) && loadType.ValueKind == JsonValueKind.String && loadType.GetString() == "loadDebugWindows")
                        _loadWindows?.Invoke();
                    if (command.ValueKind == JsonValueKind.Object &&
                        command.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var v) && v == ProtocolVersion &&
                        command.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "selectEntity" &&
                        command.TryGetProperty("entityId", out var id))
                    {
                        if (id.ValueKind == JsonValueKind.Null) { lock (_selectionLock) _selectedEntityId = null; }
                        else if (id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var entityId))
                        { lock (_selectionLock) _selectedEntityId = entityId; }
                    }
                }
                catch (JsonException) { /* Ignore malformed commands. */ }
                finally { frame.Clear(); }
            }
        }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _pending.Writer.TryComplete();
        _catalogs.Writer.TryComplete();
        _wake.Writer.TryComplete();
        try { _sender.GetAwaiter().GetResult(); }
        finally { _stop.Dispose(); }
    }
}







