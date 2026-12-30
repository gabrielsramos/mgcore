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

/// <summary>
/// One control in a window snapshot. Value controls carry their current value and limits:
/// checkbox uses Value; textInput uses TextValue, Placeholder and MaxLength; numberInput
/// uses Number, Min, Max, Step and Integer; select uses Options and Selected (-1 for none).
/// </summary>
public sealed record DebugElementDefinition(
    string Id, string Type, string Text, bool? Value = null,
    float? FontSize = null, string? Color = null, float? Size = null,
    float? Gap = null, IReadOnlyList<DebugElementDefinition>? Children = null,
    string? TextValue = null, string? Placeholder = null, int? MaxLength = null,
    double? Number = null, double? Min = null, double? Max = null, double? Step = null, bool? Integer = null,
    IReadOnlyList<string>? Options = null, int? Selected = null);
/// <summary>Revision changes each time this window is built; commands carry it to reject stale clicks.</summary>
public sealed record DebugWindowDefinition(string Id, string Title, long Revision, bool Dynamic,
    IReadOnlyList<DebugElementDefinition> Elements);

/// <summary>Builds an ordered snapshot. IDs are unique across the entire window, including rows.</summary>
public sealed class DebugWindowBuilder
{
    /// <summary>Longest text a TextInput accepts; keeps commands under the 4 KiB frame limit.</summary>
    public const int MaxTextLength = 512;

    private readonly List<DebugElementDefinition> _elements = new();
    private readonly Dictionary<string, Action> _actions;
    // Value controls (checkbox, text, number, select): the callback receives the validated value.
    private readonly Dictionary<string, Action<object>> _values;
    private readonly HashSet<string> _ids;
    private readonly int _depth;
    private bool _finished;

    public DebugWindowBuilder() : this(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal), 0) { }

    private DebugWindowBuilder(Dictionary<string, Action> actions, Dictionary<string, Action<object>> values,
        HashSet<string> ids, int depth)
    {
        _actions = actions;
        _values = values;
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
        _values.Add(id, v => onChanged((bool)v));
    }

    /// <summary>
    /// A single-line text field. The interface sends the text when Enter is pressed or the
    /// field loses focus; Escape restores the confirmed text.
    /// </summary>
    public void TextInput(string id, string label, string value, Action<string> onCommitted,
        string? placeholder = null, int maxLength = 256, float? fontSize = null, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(onCommitted);
        if (maxLength is < 1 or > MaxTextLength)
            throw new ArgumentOutOfRangeException(nameof(maxLength), $"Expected 1 to {MaxTextLength}.");
        if (value.Length > maxLength)
            throw new ArgumentException($"The value is longer than maxLength ({maxLength}).", nameof(value));
        Add(new(id, "textInput", label, FontSize: fontSize, Color: color,
            TextValue: value, Placeholder: placeholder, MaxLength: maxLength));
        _values.Add(id, v => onCommitted((string)v));
    }

    /// <summary>
    /// A number field with step buttons. Typed values are clamped to min/max by the game
    /// before <paramref name="onChanged"/> runs.
    /// </summary>
    public void NumberInput(string id, string label, double value, Action<double> onChanged,
        double? min = null, double? max = null, double step = 1, float? fontSize = null, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        AddNumber(id, label, value, v => onChanged(v), min, max, step, integer: false, fontSize, color);
    }

    /// <summary>Like <see cref="NumberInput"/>, for whole numbers; typed values are rounded.</summary>
    public void IntInput(string id, string label, int value, Action<int> onChanged,
        int? min = null, int? max = null, int step = 1, float? fontSize = null, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        if (step < 1) throw new ArgumentOutOfRangeException(nameof(step), "Expected a step of at least 1.");
        AddNumber(id, label, value, v => onChanged((int)v), min ?? int.MinValue, max ?? int.MaxValue, step,
            integer: true, fontSize, color);
    }

    /// <summary>A dropdown. <paramref name="selectedIndex"/> may be -1 when nothing is selected.</summary>
    public void Select(string id, string label, IReadOnlyList<string> options, int selectedIndex, Action<int> onChanged,
        float? fontSize = null, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onChanged);
        if (options.Any(option => option is null)) throw new ArgumentException("Options cannot be null.", nameof(options));
        if (selectedIndex < -1 || selectedIndex >= options.Count)
            throw new ArgumentOutOfRangeException(nameof(selectedIndex), "Expected -1 or the index of an option.");
        Add(new(id, "select", label, FontSize: fontSize, Color: color,
            Options: Array.AsReadOnly(options.ToArray()), Selected: selectedIndex));
        _values.Add(id, v => onChanged((int)v));
    }

    /// <summary>
    /// Shows a confirmation popup over the interface for as long as the window contains it, so
    /// use it in a dynamic window and leave it out once either callback has run. Closing the
    /// popup counts as cancelling.
    /// </summary>
    public void ConfirmDialog(string id, string question, string detail, string confirmText, Action onConfirm, Action onCancel)
    {
        ArgumentNullException.ThrowIfNull(detail);
        ArgumentNullException.ThrowIfNull(onConfirm);
        ArgumentNullException.ThrowIfNull(onCancel);
        Add(new(id, "dialog", question));
        var index = _elements.Count - 1;
        // The answers are ordinary buttons: confirm first, then cancel.
        var content = new DebugWindowBuilder(_actions, _values, _ids, _depth + 1);
        content.Label(id + "-detail", detail);
        content.Button(id + "-confirm", confirmText, onConfirm);
        content.Button(id + "-cancel", "Cancel", onCancel);
        content._finished = true;
        _elements[index] = _elements[index] with { Children = Array.AsReadOnly(content._elements.ToArray()) };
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
        var row = new DebugWindowBuilder(_actions, _values, _ids, _depth + 1);
        try { build(row); }
        finally { row._finished = true; }
        _elements[index] = _elements[index] with { Children = Array.AsReadOnly(row._elements.ToArray()) };
    }

    private void AddNumber(string id, string label, double value, Action<double> onChanged,
        double? min, double? max, double step, bool integer, float? fontSize, string? color)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "Expected a finite value.");
        if (min is { } low && !double.IsFinite(low)) throw new ArgumentOutOfRangeException(nameof(min), "Expected a finite minimum.");
        if (max is { } high && !double.IsFinite(high)) throw new ArgumentOutOfRangeException(nameof(max), "Expected a finite maximum.");
        if (min > max) throw new ArgumentException("min cannot exceed max.", nameof(min));
        if (value < min || value > max) throw new ArgumentOutOfRangeException(nameof(value), "The value is outside min/max.");
        if (!double.IsFinite(step) || step <= 0) throw new ArgumentOutOfRangeException(nameof(step), "Expected a finite step above zero.");
        Add(new(id, "numberInput", label, FontSize: fontSize, Color: color,
            Number: value, Min: min, Max: max, Step: step, Integer: integer));
        _values.Add(id, v => onChanged((double)v));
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

    internal (DebugWindowDefinition Definition, Dictionary<string, Action> Actions, Dictionary<string, Action<object>> Values) Finish(
        string id, string title, long revision, bool dynamic)
    {
        _finished = true;
        return (new(id, title, revision, dynamic, Array.AsReadOnly(_elements.ToArray())),
            new(_actions, StringComparer.Ordinal), new(_values, StringComparer.Ordinal));
    }
}
