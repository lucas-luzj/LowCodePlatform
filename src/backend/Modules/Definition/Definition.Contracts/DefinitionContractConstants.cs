namespace LowCodePlatform.Definition.Contracts;

public static class DefinitionContractConstants
{
    public const string CurrentSchemaVersion = "1.0.0";
    public const string ComputedEntitySchemaVersion = "1.1.0";
    public const string ApiVersion = "v1";

    public const string TypeApplication = "application";
    public const string TypeEntity = "entity";
    public const string TypeRelationship = "relationship";
    public const string TypeQueryDefinition = "query_definition";

    public static readonly IReadOnlySet<string> SupportedDefinitionTypes =
        new HashSet<string>(StringComparer.Ordinal)
        {
            TypeApplication,
            TypeEntity,
            TypeRelationship,
            TypeQueryDefinition
        };

    public static readonly IReadOnlySet<string> SystemFieldNames =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "id",
            "application_id",
            "entity_id",
            "owner_department_id",
            "owner_user_id",
            "created_by",
            "created_at",
            "modified_by",
            "modified_at",
            "version",
            "deleted_at",
            "deleted_by"
        };
}
