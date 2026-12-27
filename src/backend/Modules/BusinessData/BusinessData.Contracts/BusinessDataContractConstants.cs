namespace LowCodePlatform.BusinessData.Contracts;

public static class BusinessDataContractConstants
{
    public const string CurrentContractRevision = "business-data-contract/1.0.0";
    public const string MappingSchemaVersion = "1.0.0";
    public const string CompilerVersion = "1.0.0";
    public const string StorageModelSharedRecordTable = "shared_record_table";
    public const string RecordTableId = "business.business_record";

    public const int MaxAggregateDepth = 1;
    public const int MaxIndexesPerEntity = 16;
    public const int MaxUniqueIndexesPerEntity = 8;
    public const int MaxFieldsPerIndex = 4;
    public const int MaxRequestBytes = 1_048_576; // 1 MiB
    public const int MaxChildrenPerRequest = 200;
}
