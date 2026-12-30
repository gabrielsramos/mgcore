using mgcore.Rendering;

namespace mgcore.Inspection;

/// <summary>
/// The selected entity, shared by game code and the interface's entity browser. Selecting
/// from game code highlights the entity in the interface; selecting in the interface updates
/// <see cref="SelectedId"/>. Debug builds only.
/// </summary>
public static class EditorSelection
{
    private static readonly object Gate = new();
    private static Guid? _selected;
    private static bool _changePending;

    /// <summary>Set by the inspection bridge to tell the interface about game-side selections.</summary>
    internal static Action<Guid?>? Announce { get; set; }

    /// <summary>The selected entity's ID, or null. Safe from any thread.</summary>
    public static Guid? SelectedId
    {
        get { lock (Gate) return _selected; }
    }

    /// <summary>
    /// Raised on the game thread, during Update, after the selection changes, whether the change
    /// came from the interface or from game code. Receives the new ID (or null).
    /// </summary>
    public static event Action<Guid?>? Changed;

    public static void Select(RenderEntity? entity) => Select(entity?.Id);

    /// <summary>Selects an entity by ID, or clears the selection with null.</summary>
    public static void Select(Guid? id)
    {
        if (Set(id)) Announce?.Invoke(id);
    }

    public static void Clear() => Select((Guid?)null);

    /// <summary>The selected entity in <paramref name="scene"/>, or null when nothing in it is selected.</summary>
    public static RenderEntity? Find(RenderScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return SelectedId is { } id ? scene.Find(id) : null;
    }

    // A selection made in the interface is not announced back to it.
    internal static void SetFromInterface(Guid? id) => Set(id);

    internal static void DispatchChanged()
    {
        Guid? id;
        lock (Gate)
        {
            if (!_changePending) return;
            _changePending = false;
            id = _selected;
        }
        try { Changed?.Invoke(id); }
        catch (Exception error) { Console.Error.WriteLine($"[mgcore debug] A selection Changed handler failed: {error}"); }
    }

    private static bool Set(Guid? id)
    {
        lock (Gate)
        {
            if (_selected == id) return false;
            _selected = id;
            _changePending = true;
            return true;
        }
    }
}
