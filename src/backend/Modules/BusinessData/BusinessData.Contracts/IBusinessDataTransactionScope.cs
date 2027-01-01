using System.Data.Common;

namespace LowCodePlatform.BusinessData.Contracts;

/// <summary>
/// Provider-neutral handle for a transaction owned by the invoking runtime.
/// BusinessData repositories enlist in this exact connection/transaction and never commit or
/// dispose it. The transaction owner remains responsible for commit/rollback.
/// </summary>
public interface IBusinessDataTransactionScope
{
    DbConnection Connection { get; }

    DbTransaction Transaction { get; }
}
