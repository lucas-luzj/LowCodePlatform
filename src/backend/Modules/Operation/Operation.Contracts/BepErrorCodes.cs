namespace LowCodePlatform.Operation.Contracts;

/// <summary>Stable BEP error codes. Graph validation diagnostics always carry one of these codes.</summary>
public static class BepErrorCodes
{
    public const string InvalidDefinition = "BEP_INVALID_DEFINITION";
    public const string DuplicateNodeId = "BEP_DUPLICATE_NODE_ID";
    public const string DanglingEdge = "BEP_DANGLING_EDGE";
    public const string UnreachableNode = "BEP_UNREACHABLE_NODE";
    public const string EntryNodeMissing = "BEP_ENTRY_NODE_MISSING";
    public const string EndNodeMissing = "BEP_END_NODE_MISSING";
    public const string CycleNotAllowed = "BEP_CYCLE_NOT_ALLOWED";
    public const string LoopDeclarationInvalid = "BEP_LOOP_DECLARATION_INVALID";
    public const string JoinPolicyRequired = "BEP_JOIN_POLICY_REQUIRED";
    public const string PortNotFound = "BEP_PORT_NOT_FOUND";
    public const string PortTypeMismatch = "BEP_PORT_TYPE_MISMATCH";
    public const string NodeTypeUnsupported = "BEP_NODE_TYPE_UNSUPPORTED";
    public const string NodeConfigInvalid = "BEP_NODE_CONFIG_INVALID";
    public const string RetryPolicyInvalid = "BEP_RETRY_POLICY_INVALID";
    public const string TimeoutInvalid = "BEP_TIMEOUT_INVALID";
    public const string OutputMappingInvalid = "BEP_OUTPUT_MAPPING_INVALID";
    public const string TopologyInvalid = "BEP_TOPOLOGY_INVALID";
}
