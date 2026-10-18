using System.Reflection;

namespace mgcore.Inspection;

/// <summary>Game-thread-owned catalog. Discovery occurs once per game run; control changes update the cached schema.</summary>
internal sealed class DebugWindowCatalog
{
    private Dictionary<string, Dictionary<string, Action>> _actions = new(StringComparer.Ordinal);
    private Dictionary<string, Dictionary<string, Action<bool>>> _checkboxes = new(StringComparer.Ordinal);
    internal IReadOnlyList<DebugWindowDefinition> Windows { get; private set; } = Array.Empty<DebugWindowDefinition>();
    internal IReadOnlyList<string> Errors { get; private set; } = Array.Empty<string>();
    internal long Revision { get; private set; }

    internal void Refresh(Assembly assembly, DebugContext context)
    {
        var windows = new List<DebugWindowDefinition>();
        var errors = new List<string>();
        var actions = new Dictionary<string, Dictionary<string, Action>>(StringComparer.Ordinal);
        var checkboxes = new Dictionary<string, Dictionary<string, Action<bool>>>(StringComparer.Ordinal);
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
                var window = (IDebugWindow)Activator.CreateInstance(type)!;
                var builder = new DebugWindowBuilder();
                window.Build(builder, context);
                var id = type.FullName!;
                var built = builder.Finish(id, attribute.Title);
                windows.Add(built.Definition);
                actions.Add(id, built.Actions);
                checkboxes.Add(id, built.Checkboxes);
            }
            catch (Exception error)
            {
                errors.Add($"{type.FullName}: {error.GetBaseException().Message}");
            }
        }
        _actions = actions;
        _checkboxes = checkboxes;
        Windows = windows.AsReadOnly();
        Errors = errors.AsReadOnly();
        Revision++;
    }

    // Revision prevents clicks from an old schema invoking newly replaced callbacks.
    internal bool Invoke(long revision, string windowId, string controlId)
    {
        if (revision != Revision || !_actions.TryGetValue(windowId, out var controls) ||
            !controls.TryGetValue(controlId, out var action)) return false;
        action();
        return true;
    }

    internal bool SetCheckbox(long revision, string windowId, string controlId, bool value)
    {
        if (revision != Revision || !_checkboxes.TryGetValue(windowId, out var controls) ||
            !controls.TryGetValue(controlId, out var action)) return false;
        var window = Windows.First(w => w.Id == windowId);
        var element = FindElement(window.Elements, controlId)!;
        if (element.Value == value) return true;
        action(value);
        var elements = UpdateElements(window.Elements, controlId, value);
        Windows = Array.AsReadOnly(Windows.Select(w => w.Id == windowId
            ? w with { Elements = Array.AsReadOnly(elements) } : w).ToArray());
        return true;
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

    internal void Clear()
    {
        _actions.Clear();
        _checkboxes.Clear();
        Windows = Array.Empty<DebugWindowDefinition>();
        Errors = Array.Empty<string>();
        Revision++;
    }
}


