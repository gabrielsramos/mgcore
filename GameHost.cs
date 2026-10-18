using Microsoft.Xna.Framework;
#if DEBUG
using mgcore.Inspection;
#endif

namespace mgcore;

/// <summary>Runs a game through the mgcore host entry point.</summary>
public static class GameHost
{
    /// <summary>
    /// Runs the supplied game. The caller retains ownership and must dispose it.
    /// </summary>
    public static void Run(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
#if DEBUG
        DebugRuntime? debug = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                    SceneInspectionBridge.PipeEnvironmentVariable)))
            {
                debug = new DebugRuntime(game);
                game.Components.Add(debug);
            }
            game.Run();
        }
        finally
        {
            if (debug is not null)
            {
                game.Components.Remove(debug);
                debug.Dispose();
            }
        }
#else
        game.Run();
#endif
    }
}

