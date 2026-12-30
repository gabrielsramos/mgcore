using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Xna.Framework;

namespace mgcore.Inspection;

/// <summary>Owns one host session and dispatches bounded debug work on Update.</summary>
internal sealed class DebugRuntime : GameComponent
{
    private const int Capacity = 256;
    private const int CommandsPerUpdate = 32;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(50);
    // Window IDs asked to refresh from any thread; a set, so repeated requests combine.
    private readonly ConcurrentDictionary<string, byte> _refreshRequests = new(StringComparer.Ordinal);
    private long _lastRefresh;
    private readonly object _gate = new();
    private readonly Queue<Action<DebugContext>> _commands = new();
    private readonly DebugContext _context;
    private bool _stopped;
    private bool _windowsLoaded;
    private readonly SceneInspectionBridge? _bridge;
    internal DebugWindowCatalog Windows { get; } = new();

    internal DebugRuntime(Game game) : base(game)
    {
        if (SceneInspectionBridge.Hosted is not null)
            throw new InvalidOperationException("Only one inspected game host can run at a time.");
        _context = new DebugContext(game);
        game.Services.AddService<DebugContext>(_context);
        _context.SetRefreshHandler(type => _refreshRequests.TryAdd(type.FullName!, 0));
        _bridge = SceneInspectionBridge.FromEnvironment(() =>
        {
            if (!TryEnqueue(context =>
            {
                if (!_windowsLoaded)
                {
                    // The game's windows, then the tools mgcore provides to every game.
                    Windows.Refresh([game.GetType().Assembly, typeof(DebugRuntime).Assembly], context);
                    _windowsLoaded = true;
                }
                _bridge?.PublishWindows(Windows);
            })) Console.Error.WriteLine("[mgcore debug] Window load rejected: command queue unavailable.");
        }, (revision, windowId, controlId) =>
        {
            if (!TryEnqueue(_ =>
            {
                if (!Windows.Invoke(revision, windowId, controlId, out var changed))
                    Console.Error.WriteLine("[mgcore debug] Button rejected: stale window or unknown control.");
                else if (changed)
                    _bridge?.PublishWindows(Windows);
            })) Console.Error.WriteLine("[mgcore debug] Button rejected: command queue unavailable.");
        }, (revision, windowId, controlId, value) =>
        {
            if (!TryEnqueue(_ =>
            {
                try
                {
                    if (!Windows.SetValue(revision, windowId, controlId, value))
                        Console.Error.WriteLine($"[mgcore debug] Value for {controlId} rejected: stale window, unknown control or invalid value.");
                }
                finally { _bridge?.PublishWindows(Windows); }
            })) Console.Error.WriteLine("[mgcore debug] Value rejected: command queue unavailable.");
        });
        SceneInspectionBridge.Hosted = _bridge;
    }

    // Transport callers receive false when the session is stopped or overloaded.
    internal bool TryEnqueue(Action<DebugContext> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_gate)
        {
            if (_stopped || _commands.Count >= Capacity) return false;
            _commands.Enqueue(command);
            return true;
        }
    }

    public override void Update(GameTime gameTime)
    {
        for (var i = 0; i < CommandsPerUpdate; i++)
        {
            Action<DebugContext> command;
            lock (_gate)
            {
                if (_stopped || !_commands.TryDequeue(out command!)) break;
            }
            try { command(_context); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[mgcore debug] Command failed: {error}");
            }
        }
        EditorSelection.DispatchChanged();
        RefreshDynamicWindows();
        base.Update(gameTime);
    }

    private void RefreshDynamicWindows()
    {
        foreach (var id in _refreshRequests.Keys)
            if (_refreshRequests.TryRemove(id, out _)) Windows.RequestRefresh(id);
        if (!Windows.HasPendingRefresh || Stopwatch.GetElapsedTime(_lastRefresh) < RefreshInterval) return;
        _lastRefresh = Stopwatch.GetTimestamp();
        try
        {
            if (Windows.RebuildPending()) _bridge?.PublishWindows(Windows);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[mgcore debug] Window refresh failed: {error}");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                _stopped = true;
                _commands.Clear();
            }
            if (ReferenceEquals(Game.Services.GetService<DebugContext>(), _context))
                Game.Services.RemoveService(typeof(DebugContext));
            if (ReferenceEquals(SceneInspectionBridge.Hosted, _bridge))
                SceneInspectionBridge.Hosted = null;
            _bridge?.Dispose();
            _refreshRequests.Clear();
            Windows.Clear();
            _context.Invalidate();
        }
        base.Dispose(disposing);
    }
}







