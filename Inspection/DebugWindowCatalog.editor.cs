using System.Reflection;

namespace mgcore.Inspection;

/// <summary>
/// Game-thread-owned catalog. Discovery occurs once per game run. Each window has its own
/// revision, so rebuilding a dynamic window never invalidates clicks in the others.
/// </summary>
internal sealed class DebugWindowCatalog
{
    private sealed class Entry(string id, string title, bool dynamic, IDebugWindow instance)
    {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public bool Dynamic { get; } = dynamic;
        public IDebugWindow Instance { get; } = instance;
        public DebugWindowDefinition Definition { get; set; } = null!;
        public Dictionary<string, Action> Actions { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Action<bool>> Checkboxes { get; set; } = new(StringComparer.Ordinal);
        public string? BuildError { get; set; }
    }

    private readonly List<Entry> _entries = new();
    private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);
    private List<string> _discoveryErrors = new();
    private DebugContext? _context;
    // Shared by all windows so a revision is never reused, even across rediscovery.
    private long _nextWindowRevision;
    // Set when a rebuild error first appears, so the catalog is resent to show it.
    private bool _errorsChanged;

    internal IReadOnlyList<DebugWindowDefinition> Windows => _entries.Select(e => e.Definition).ToArray();

    internal IReadOnlyList<string> Errors => _discoveryErrors
        .Concat(_entries.Where(e => e.BuildError is not null).Select(e => $"{e.Id}: {e.BuildError}"))
        .ToArray();

    /// <summary>Changes only when windows are discovered or cleared.</summary>
    internal long Revision { get; private set; }

    internal bool HasPendingRefresh => _dirty.Count > 0;

    internal void Refresh(Assembly assembly, DebugContext context)
    {
        _entries.Clear();
        _dirty.Clear();
        _context = context;
        var errors = new List<string>();
        IEnumerable<Type> types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error)
        {
            types = error.Types.OfType<Type>();
            errors.AddRange(error.LoaderExceptions.OfType<Exception>().Select(e => e.Message));
        }
        foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            try
            {
                var attribute = type.GetCustomAttribute<DebugWindowAttribute>();
                if (attribute is null) continue;
                if (!type.IsVisible || type.IsAbstract || type.ContainsGenericParameters ||
                    !typeof(IDebugWindow).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
                    throw new InvalidOperationException("Expected a public, concrete IDebugWindow with a public parameterless constructor.");
                var entry = new Entry(type.FullName!, attribute.Title, attribute.Dynamic,
                    (IDebugWindow)Activator.CreateInstance(type)!);
                Build(entry);
                _entries.Add(entry);
            }
            catch (Exception error)
            {
                errors.Add($"{type.FullName}: {error.GetBaseException().Message}");
            }
        }
        _discoveryErrors = errors;
        Revision++;
    }

    /// <summary>Queues a rebuild of a dynamic window; applied by <see cref="RebuildPending"/>.</summary>
    internal void RequestRefresh(string windowId)
    {
        if (_entries.Any(e => e.Id == windowId && e.Dynamic)) _dirty.Add(windowId);
    }

    /// <summary>Rebuilds queued windows. Returns whether any window changed.</summary>
    internal bool RebuildPending()
    {
        var changed = false;
        foreach (var entry in _entries.Where(e => _dirty.Contains(e.Id)))
            changed |= TryRebuild(entry);
        _dirty.Clear();
        return changed | TakeErrorsChanged();
    }

    // Revision rejects clicks made on an older build of the window.
    internal bool Invoke(long revision, string windowId, string controlId, out bool changed)
    {
        changed = false;
        if (Find(windowId, revision) is not { } entry || !entry.Actions.TryGetValue(controlId, out var action)) return false;
        action();
        if (entry.Dynamic) changed = TryRebuild(entry) | TakeErrorsChanged();
        return true;
    }

    internal bool SetCheckbox(long revision, string windowId, string controlId, bool value)
    {
        if (Find(windowId, revision) is not { } entry || !entry.Checkboxes.TryGetValue(controlId, out var action)) return false;
        var element = FindElement(entry.Definition.Elements, controlId)!;
        if (element.Value == value) return true;
        action(value);
        if (entry.Dynamic)
        {
            // Build decides the shown value; keep the cached one if the rebuild fails.
            if (TryRebuild(entry)) return true;
        }
        entry.Definition = entry.Definition with
        {
            Elements = Array.AsReadOnly(UpdateElements(entry.Definition.Elements, controlId, value))
        };
        return true;
    }

    internal void Clear()
    {
        _entries.Clear();
        _dirty.Clear();
        _discoveryErrors = new();
        _context = null;
        Revision++;
    }

    private Entry? Find(string windowId, long revision) =>
        _entries.FirstOrDefault(e => e.Id == windowId && e.Definition.Revision == revision);

    private void Build(Entry entry)
    {
        var builder = new DebugWindowBuilder();
        entry.Instance.Build(builder, _context ?? throw new InvalidOperationException("The catalog has no context."));
        var built = builder.Finish(entry.Id, entry.Title, ++_nextWindowRevision, entry.Dynamic);
        entry.Definition = built.Definition;
        entry.Actions = built.Actions;
        entry.Checkboxes = built.Checkboxes;
        entry.BuildError = null;
    }

    // Returns whether the window was rebuilt. A failure keeps the last good window and
    // reports each distinct error once.
    private bool TryRebuild(Entry entry)
    {
        try
        {
            var hadError = entry.BuildError is not null;
            Build(entry);
            _errorsChanged |= hadError;
            return true;
        }
        catch (Exception error)
        {
            var message = error.GetBaseException().Message;
            if (entry.BuildError != message)
            {
                Console.Error.WriteLine($"[mgcore debug] Rebuilding {entry.Id} failed: {error}");
                entry.BuildError = message;
                _errorsChanged = true;
            }
            return false;
        }
    }

    private bool TakeErrorsChanged()
    {
        var changed = _errorsChanged;
        _errorsChanged = false;
        return changed;
    }

    private static DebugElementDefinition? FindElement(IReadOnlyList<DebugElementDefinition> elements, string id)
    {
        foreach (var element in elements)
        {
            if (element.Id == id) return element;
            if (element.Children is { } children && FindElement(children, id) is { } found) return found;
        }
        return null;
    }

    private static DebugElementDefinition[] UpdateElements(IReadOnlyList<DebugElementDefinition> elements, string id, bool value) =>
        elements.Select(element => element.Id == id ? element with { Value = value }
            : element.Children is { } children ? element with { Children = Array.AsReadOnly(UpdateElements(children, id, value)) }
            : element).ToArray();
}
