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
        public Dictionary<string, Action<object>> Values { get; set; } = new(StringComparer.Ordinal);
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

    /// <summary>Finds the windows in each assembly, in the order given.</summary>
    internal void Refresh(IReadOnlyList<Assembly> assemblies, DebugContext context)
    {
        _entries.Clear();
        _dirty.Clear();
        _context = context;
        var errors = new List<string>();
        foreach (var assembly in assemblies) Discover(assembly, errors);
        _discoveryErrors = errors;
        Revision++;
    }

    private void Discover(Assembly assembly, List<string> errors)
    {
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

    /// <summary>
    /// Applies a value from the interface: bool for checkbox, string for textInput, double for
    /// numberInput, int for select. Invalid values are rejected; numbers are clamped (and
    /// rounded for whole-number fields) before the callback runs.
    /// </summary>
    internal bool SetValue(long revision, string windowId, string controlId, object value)
    {
        if (Find(windowId, revision) is not { } entry || !entry.Values.TryGetValue(controlId, out var action)) return false;
        var element = FindElement(entry.Definition.Elements, controlId)!;
        if (Normalize(element, value) is not { } accepted) return false;
        if (IsCurrent(element, accepted)) return true;
        action(accepted);
        if (entry.Dynamic)
        {
            // Build decides the shown value; keep the cached one if the rebuild fails.
            if (TryRebuild(entry)) return true;
        }
        entry.Definition = entry.Definition with
        {
            Elements = Array.AsReadOnly(UpdateElements(entry.Definition.Elements, controlId, accepted))
        };
        return true;
    }

    private static object? Normalize(DebugElementDefinition element, object value) => (element.Type, value) switch
    {
        ("checkbox", bool flag) => flag,
        ("textInput", string text) when text.Length <= (element.MaxLength ?? DebugWindowBuilder.MaxTextLength) => text,
        ("numberInput", double number) when double.IsFinite(number) => ClampNumber(element, number),
        ("select", int index) when element.Options is { } options && index >= 0 && index < options.Count => index,
        _ => null
    };

    private static double ClampNumber(DebugElementDefinition element, double number)
    {
        if (element.Integer == true) number = Math.Round(number, MidpointRounding.AwayFromZero);
        if (element.Min is { } min) number = Math.Max(min, number);
        if (element.Max is { } max) number = Math.Min(max, number);
        return number;
    }

    private static bool IsCurrent(DebugElementDefinition element, object value) => value switch
    {
        bool flag => element.Value == flag,
        string text => element.TextValue == text,
        double number => element.Number == number,
        int index => element.Selected == index,
        _ => false
    };

    private static DebugElementDefinition WithValue(DebugElementDefinition element, object value) => value switch
    {
        bool flag => element with { Value = flag },
        string text => element with { TextValue = text },
        double number => element with { Number = number },
        int index => element with { Selected = index },
        _ => element
    };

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
        entry.Values = built.Values;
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

    private static DebugElementDefinition[] UpdateElements(IReadOnlyList<DebugElementDefinition> elements, string id, object value) =>
        elements.Select(element => element.Id == id ? WithValue(element, value)
            : element.Children is { } children ? element with { Children = Array.AsReadOnly(UpdateElements(children, id, value)) }
            : element).ToArray();
}
