namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class InMemoryFieldTypeRegistry : IFieldTypeRegistry
{
    private readonly Dictionary<string, IFieldTypeDefinition> _definitions = new(StringComparer.Ordinal);

    public void Register(IFieldTypeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (string.IsNullOrWhiteSpace(definition.TypeId))
        {
            throw new ArgumentException("Field type definition must provide a non-empty TypeId.", nameof(definition));
        }

        if (!_definitions.TryAdd(definition.TypeId, definition))
        {
            throw new InvalidOperationException($"Field type '{definition.TypeId}' is already registered.");
        }
    }

    public IFieldTypeDefinition? Get(string typeId)
    {
        if (string.IsNullOrEmpty(typeId))
        {
            return null;
        }

        return _definitions.TryGetValue(typeId, out var definition) ? definition : null;
    }

    public bool IsRegistered(string typeId) =>
        !string.IsNullOrEmpty(typeId) && _definitions.ContainsKey(typeId);

    public IReadOnlyCollection<IFieldTypeDefinition> ListAll() => _definitions.Values.ToArray();
}
