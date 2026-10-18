using Microsoft.Xna.Framework;

namespace mgcore.Inspection;

/// <summary>Provides debug windows with access to the running game.</summary>
public sealed class DebugContext
{
    private Game? _game;

    internal DebugContext(Game game) => _game = game;

    /// <summary>Returns the running game, checked against the requested type.</summary>
    public T GetGame<T>() where T : Game
    {
        var game = _game ?? throw new ObjectDisposedException(nameof(DebugContext));
        return game as T ?? throw new InvalidOperationException(
            $"The running game is {game.GetType().FullName}, not {typeof(T).FullName}.");
    }

    internal void Invalidate() => _game = null;
}
