using System.Text.Json;
using LowCodePlatform.Operation.Application.Services;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class OperationInputHasherTests
{
    private static readonly Guid ApplicationId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid PrincipalId = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid DepartmentId = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid TargetRecordId = Guid.Parse("00000000-0000-0000-0000-000000000004");
    private static readonly Guid OtherRecordId = Guid.Parse("00000000-0000-0000-0000-000000000005");
    private static readonly Guid OtherDepartmentId = Guid.Parse("00000000-0000-0000-0000-000000000006");
    private static readonly Guid OtherPrincipalId = Guid.Parse("00000000-0000-0000-0000-000000000007");

    [Fact]
    public void U01_Fingerprint_MatchesFrozenCanonicalJsonContract()
    {
        var input = Parse("""{"b":2,"a":1}""");

        var fingerprint = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId,
            "approve_sales_order",
            1,
            PrincipalId,
            activeDepartmentId: null,
            TargetRecordId,
            expectedVersion: 1,
            input);

        const string canonicalJson =
            """{"active_department_id":null,"application_id":"00000000-0000-0000-0000-000000000001","expected_version":1,"input":{"a":1,"b":2},"operation_id":"approve_sales_order","operation_version":1,"principal_id":"00000000-0000-0000-0000-000000000002","target_record_id":"00000000-0000-0000-0000-000000000004"}""";

        Assert.Equal(OperationInputHasher.ComputeSha256Hex(canonicalJson), fingerprint);
        Assert.Equal(64, fingerprint.Length);
        Assert.Equal(fingerprint.ToLowerInvariant(), fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", fingerprint);
    }

    [Fact]
    public void U01_Fingerprint_IsIndependentOfInputKeyOrder()
    {
        var first = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId,
            "approve_sales_order",
            1,
            PrincipalId,
            DepartmentId,
            TargetRecordId,
            expectedVersion: 1,
            Parse("""{"a":1,"b":{"y":true,"x":"v"}}"""));

        var second = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId,
            "approve_sales_order",
            1,
            PrincipalId,
            DepartmentId,
            TargetRecordId,
            expectedVersion: 1,
            Parse("""{"b":{"x":"v","y":true},"a":1}"""));

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("target_record_id")]
    [InlineData("expected_version")]
    [InlineData("principal_id")]
    [InlineData("active_department_id")]
    [InlineData("input")]
    public void U01_Fingerprint_IsSensitiveToEachFrozenField(string field)
    {
        var baseline = ComputeBaseline();

        var changed = field switch
        {
            "target_record_id" => OperationInputHasher.ComputeRequestFingerprint(
                ApplicationId, "approve_sales_order", 1, PrincipalId, DepartmentId, OtherRecordId, 1, Parse("""{"a":1}""")),
            "expected_version" => OperationInputHasher.ComputeRequestFingerprint(
                ApplicationId, "approve_sales_order", 1, PrincipalId, DepartmentId, TargetRecordId, 2, Parse("""{"a":1}""")),
            "principal_id" => OperationInputHasher.ComputeRequestFingerprint(
                ApplicationId, "approve_sales_order", 1, OtherPrincipalId, DepartmentId, TargetRecordId, 1, Parse("""{"a":1}""")),
            "active_department_id" => OperationInputHasher.ComputeRequestFingerprint(
                ApplicationId, "approve_sales_order", 1, PrincipalId, OtherDepartmentId, TargetRecordId, 1, Parse("""{"a":1}""")),
            "input" => OperationInputHasher.ComputeRequestFingerprint(
                ApplicationId, "approve_sales_order", 1, PrincipalId, DepartmentId, TargetRecordId, 1, Parse("""{"a":2}""")),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        Assert.NotEqual(baseline, changed);
    }

    [Fact]
    public void U01_Fingerprint_DistinguishesNullFromPresentOptionalFields()
    {
        var input = Parse("""{"a":1}""");

        var withNulls = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId, "approve_sales_order", 1, PrincipalId, null, null, null, input);
        var withDepartment = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId, "approve_sales_order", 1, PrincipalId, DepartmentId, null, null, input);
        var withTarget = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId, "approve_sales_order", 1, PrincipalId, null, TargetRecordId, null, input);
        var withExpectedVersion = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId, "approve_sales_order", 1, PrincipalId, null, null, 1, input);

        Assert.NotEqual(withNulls, withDepartment);
        Assert.NotEqual(withNulls, withTarget);
        Assert.NotEqual(withNulls, withExpectedVersion);
        Assert.NotEqual(withTarget, withExpectedVersion);
    }

    [Fact]
    public void U01_Fingerprint_TreatsMissingNullAndEmptyObjectInputAlike()
    {
        var emptyObject = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId, "approve_sales_order", 1, PrincipalId, DepartmentId, TargetRecordId, 1, Parse("{}"));
        var undefined = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId, "approve_sales_order", 1, PrincipalId, DepartmentId, TargetRecordId, 1, default);
        var nullElement = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId, "approve_sales_order", 1, PrincipalId, DepartmentId, TargetRecordId, 1, Parse("null"));

        Assert.Equal(emptyObject, undefined);
        Assert.Equal(emptyObject, nullElement);
    }

    private static string ComputeBaseline() =>
        OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId,
            "approve_sales_order",
            1,
            PrincipalId,
            DepartmentId,
            TargetRecordId,
            expectedVersion: 1,
            Parse("""{"a":1}"""));

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
