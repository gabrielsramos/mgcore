namespace mgcore.Inspection;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DebugWindowAttribute(string title) : Attribute
{
    public string Title { get; } = string.IsNullOrWhiteSpace(title)
        ? throw new ArgumentException("A window title is required.", nameof(title)) : title;

    /// <summary>
    /// Rebuilt after its own buttons and checkboxes run, and when game code calls
    /// <see cref="DebugContext.Refresh{T}"/>. Other windows are built once per run.
    /// </summary>
    public bool Dynamic { get; set; }
}

/// <summary>Implement on a public class with a public parameterless constructor.</summary>
public interface IDebugWindow
{
    void Build(DebugWindowBuilder ui, DebugContext context);
}

public sealed record DebugElementDefinition(
    string Id, string Type, string Text, bool? Value = null,
    float? FontSize = null, string? Color = null, float? Size = null,
    float? Gap = null, IReadOnlyList<DebugElementDefinition>? Children = null);
/// <summary>Revision changes each time this window is built; commands carry it to reject stale clicks.</summary>
public sealed record DebugWindowDefinition(string Id, string Title, long Revision, bool Dynamic,
    IReadOnlyList<DebugElementDefinition> Elements);

/// <summary>Builds an ordered snapshot. IDs are unique across the entire window, including rows.</summary>
public sealed class DebugWindowBuilder
{
    private readonly List<DebugElementDefinition> _elements = new();
    private readonly Dictionary<string, Action> _actions;
    private readonly Dictionary<string, Action<bool>> _checkboxes;
    private readonly HashSet<string> _ids;
    private readonly int _depth;
    private bool _finished;

    public DebugWindowBuilder() : this(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal), 0) { }

    private DebugWindowBuilder(Dictionary<string, Action> actions, Dictionary<string, Action<bool>> checkboxes,
        HashSet<string> ids, int depth)
    {
        _actions = actions;
        _checkboxes = checkboxes;
        _ids = ids;
        _depth = depth;
    }

    public void Label(string id, string text, float? fontSize = null, string? color = null) =>
        Add(new(id, "label", text, FontSize: fontSize, Color: color));

    public void Button(string id, string text, Action onClick, float? fontSize = null, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(onClick);
        Add(new(id, "button", text, FontSize: fontSize, Color: color));
        _actions.Add(id, onClick);
    }

    public void Separator(string id) => Add(new(id, "separator", ""));

    public void Checkbox(string id, string text, bool value, Action<bool> onChanged,
        float? fontSize = null, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        Add(new(id, "checkbox", text, value, fontSize, color));
        _checkboxes.Add(id, onChanged);
    }

    /// <summary>Adds an extra spacer, measured in logical pixels, in either a row or the vertical canvas.</summary>
    public void Space(string id, float size = 8)
    {
        ValidateSize(size, nameof(size), 0, 4096);
        Add(new(id, "space", "", Size: size));
    }

    /// <summary>Groups controls horizontally, wrapping at the sidebar edge.</summary>
    public void Row(string id, Action<DebugWindowBuilder> build, float gap = 8)
    {
        ArgumentNullException.ThrowIfNull(build);
        ValidateSize(gap, nameof(gap), 0, 256);
        if (_depth >= 16) throw new InvalidOperationException("Rows may nest at most 16 levels.");
        Add(new(id, "row", "", Gap: gap));
        var index = _elements.Count - 1;
        var row = new DebugWindowBuilder(_actions, _checkboxes, _ids, _depth + 1);
        try { build(row); }
        finally { row._finished = true; }
        _elements[index] = _elements[index] with { Children = Array.AsReadOnly(row._elements.ToArray()) };
    }

    private void Add(DebugElementDefinition element)
    {
        if (_finished) throw new InvalidOperationException("This window builder has finished.");
        ArgumentException.ThrowIfNullOrWhiteSpace(element.Id);
        ArgumentNullException.ThrowIfNull(element.Text);
        if (element.FontSize is { } fontSize) ValidateSize(fontSize, nameof(element.FontSize), 1, 128);
        if (element.Color is { } color && (color.Length != 7 || color[0] != '#' ||
            !uint.TryParse(color.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out _)))
            throw new ArgumentException("Text color must use #RRGGBB.", nameof(element.Color));
        if (!_ids.Add(element.Id)) throw new ArgumentException($"Duplicate control ID: {element.Id}", nameof(element.Id));
        _elements.Add(element);
    }

    private static void ValidateSize(float value, string name, float minimum, float maximum)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentOutOfRangeException(name, $"Expected a finite value between {minimum} and {maximum}.");
    }

    internal (DebugWindowDefinition Definition, Dictionary<string, Action> Actions, Dictionary<string, Action<bool>> Checkboxes) Finish(
        string id, string title, long revision, bool dynamic)
    {
        _finished = true;
        return (new(id, title, revision, dynamic, Array.AsReadOnly(_elements.ToArray())),
            new(_actions, StringComparer.Ordinal), new(_checkboxes, StringComparer.Ordinal));
    }
}
