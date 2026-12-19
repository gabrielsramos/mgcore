using System.Collections.Concurrent;
using System.Reflection;

namespace mgcore.Rendering;

/// <summary>
/// Marks a type as entity component data. The key identifies the component in saved data and
/// in the inspector, so keep it stable across renames (for example "frog.tiles"). Prefer sealed
/// records: a component is replaced as a whole with <see cref="RenderEntity.Set{T}"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EntityComponentAttribute(string key) : Attribute
{
    public string Key { get; } = string.IsNullOrWhiteSpace(key)
        ? throw new ArgumentException("A component key is required.", nameof(key)) : key;
}

internal static class EntityComponentKeys
{
    private static readonly ConcurrentDictionary<Type, string> Keys = new();

    internal static string Of(Type type) => Keys.GetOrAdd(type, static t =>
        t.GetCustomAttribute<EntityComponentAttribute>()?.Key ?? throw new ArgumentException(
            $"{t.FullName} is not marked with [EntityComponent].", nameof(type)));
}
