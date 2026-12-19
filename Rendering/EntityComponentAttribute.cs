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

    /// <summary>Finds component types by key. Two types with the same key are an error.</summary>
    internal static IReadOnlyDictionary<string, Type> Discover(IEnumerable<Assembly> assemblies)
    {
        var found = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var assembly in assemblies.Distinct())
        {
            IEnumerable<Type> types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException error) { types = error.Types.OfType<Type>(); }
            foreach (var type in types)
            {
                if (type.GetCustomAttribute<EntityComponentAttribute>() is not { } attribute) continue;
                if (type.IsAbstract || type.ContainsGenericParameters)
                    throw new InvalidOperationException(
                        $"[EntityComponent] {type.FullName} must be a concrete, non-generic class.");
                if (found.TryGetValue(attribute.Key, out var existing))
                    throw new InvalidOperationException(
                        $"Component key \"{attribute.Key}\" is used by both {existing.FullName} and {type.FullName}.");
                found.Add(attribute.Key, type);
            }
        }
        return found;
    }
}
