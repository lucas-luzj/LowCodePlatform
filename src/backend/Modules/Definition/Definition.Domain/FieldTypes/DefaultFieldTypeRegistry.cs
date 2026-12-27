namespace LowCodePlatform.Definition.Domain.FieldTypes;

public static class DefaultFieldTypeRegistry
{
    public static IFieldTypeRegistry Create()
    {
        var registry = new InMemoryFieldTypeRegistry();

        // Implemented types (IsDefinedOnly = false)
        registry.Register(new StringFieldType());
        registry.Register(new IntegerFieldType());
        registry.Register(new DecimalFieldType());
        registry.Register(new BooleanFieldType());
        registry.Register(new DateFieldType());
        registry.Register(new DateTimeFieldType());
        registry.Register(new UuidFieldType());
        registry.Register(new EnumFieldType());
        registry.Register(new MoneyFieldType());
        registry.Register(new QuantityFieldType());
        registry.Register(new ReferenceFieldType());
        registry.Register(new PhoneFieldType());
        registry.Register(new EmailFieldType());

        // Defined-only placeholders (IsDefinedOnly = true)
        registry.Register(new FileFieldType());
        registry.Register(new ArrayFieldType());
        registry.Register(new ObjectFieldType());

        return registry;
    }
}
