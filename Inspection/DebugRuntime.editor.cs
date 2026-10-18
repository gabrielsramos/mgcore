using Microsoft.Xna.Framework;

namespace mgcore.Inspection;

/// <summary>Owns one host session and dispatches bounded debug work on Update.</summary>
internal sealed class DebugRuntime : GameComponent
{
    private const int Capacity = 256;
    private const int CommandsPerUpdate = 32;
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
        _bridge = SceneInspectionBridge.FromEnvironment(() =>
        {
            if (!TryEnqueue(context =>
            {
                if (!_windowsLoaded)
                {
                    Windows.Refresh(game.GetType().Assembly, context);
                    _windowsLoaded = true;
                }
                _bridge?.PublishWindows(Windows);
            })) Console.Error.WriteLine("[mgcore debug] Window load rejected: command queue unavailable.");
        }, (revision, windowId, controlId) =>
        {
            if (!TryEnqueue(_ =>
            {
                if (!Windows.Invoke(revision, windowId, controlId))
                    Console.Error.WriteLine("[mgcore debug] Button rejected: stale catalog or unknown control.");
            })) Console.Error.WriteLine("[mgcore debug] Button rejected: command queue unavailable.");
        }, (revision, windowId, controlId, value) =>
        {
            if (!TryEnqueue(_ =>
            {
                try
                {
                    if (!Windows.SetCheckbox(revision, windowId, controlId, value))
                        Console.Error.WriteLine("[mgcore debug] Checkbox rejected: stale catalog or unknown control.");
                }
                finally { _bridge?.PublishWindows(Windows); }
            })) Console.Error.WriteLine("[mgcore debug] Checkbox rejected: command queue unavailable.");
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
        base.Update(gameTime);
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
            Windows.Clear();
            _context.Invalidate();
        }
        base.Dispose(disposing);
    }
}







