using System.Reflection;
using Microsoft.Xna.Framework;

namespace mgcore.Inspection;

/// <summary>Provides debug windows with access to the running game.</summary>
public sealed class DebugContext
{
    private Game? _game;
    private volatile Action<Type>? _refresh;

    internal DebugContext(Game game) => _game = game;

    /// <summary>Returns the running game, checked against the requested type.</summary>
    public T GetGame<T>() where T : Game
    {
        var game = _game ?? throw new ObjectDisposedException(nameof(DebugContext));
        return game as T ?? throw new InvalidOperationException(
            $"The running game is {game.GetType().FullName}, not {typeof(T).FullName}.");
    }

    /// <summary>
    /// Asks for a dynamic window to be rebuilt and resent. Safe from any thread; requests are
    /// combined and applied on Update, at most 20 times per second. Does nothing before the
    /// interface has loaded the windows or after the session ends.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window is not marked Dynamic = true.</exception>
    public void Refresh<T>() where T : IDebugWindow
    {
        if (typeof(T).GetCustomAttribute<DebugWindowAttribute>() is not { Dynamic: true })
            throw new InvalidOperationException(
                $"{typeof(T).FullName} is not a dynamic debug window; mark it [DebugWindow(\"...\", Dynamic = true)].");
        _refresh?.Invoke(typeof(T));
    }

    internal void SetRefreshHandler(Action<Type> refresh) => _refresh = refresh;

    internal void Invalidate()
    {
        _refresh = null;
        _game = null;
    }
}
