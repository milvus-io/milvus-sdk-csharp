using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Types;

/// <summary>
/// An optional row-level version comparison applied to an upsert, mirroring the proto
/// <c>WriteCondition</c> message and pymilvus's <c>write_condition</c> parameter. When set, the upsert
/// writes a row only when the comparison against the stored value of <see cref="Field" /> holds, and it
/// implies a partial update. Only rows that pass the condition appear in the response's
/// <see cref="Responses.Dml.MutationResp.SuccessIndex" />; omitted or skipped rows do not.
/// </summary>
/// <remarks>
/// <see cref="Field" /> must be an ordinary Int8/Int16/Int32/Int64 scalar column — not a primary key,
/// partition key, clustering key, dynamic field or struct sub-field — and must be supplied in the upsert
/// data. <see cref="WriteConditionOp.Gt" /> permits operations on non-version fields;
/// <see cref="WriteConditionOp.Gte" /> requires REPLACE operations everywhere; the version field itself
/// only permits REPLACE.
/// </remarks>
public sealed class WriteCondition
{
    /// <summary>
    /// The ordinary Int8/Int16/Int32/Int64 scalar column compared by this condition. Must not be a primary
    /// key, partition key, clustering key, dynamic field or struct sub-field.
    /// </summary>
    public string Field { get; set; } = "";

    /// <summary>
    /// The comparison applied between the incoming and the stored value of <see cref="Field" />. Defaults to
    /// <see cref="WriteConditionOp.Gt" /> when not set explicitly.
    /// </summary>
    public WriteConditionOp Op { get; set; } = WriteConditionOp.Gt;

    /// <summary>
    /// The policy applied when no stored row matches the primary key. Defaults to
    /// <see cref="WriteConditionMissingRowPolicy.InsertIfMissing" />.
    /// </summary>
    public WriteConditionMissingRowPolicy OnMissing { get; set; } = WriteConditionMissingRowPolicy.InsertIfMissing;

    internal Grpc.WriteCondition ToGrpc()
    {
        Verify.NotNullOrWhiteSpace(Field);

        // The proto treats op as explicit (OP_UNSPECIFIED = 0) and pymilvus rejects a missing/invalid op with
        // ParamError; reject an explicit Unspecified or out-of-range value here so it can never be cast onto the
        // wire as OP_UNSPECIFIED or an undefined proto Op (mirroring pymilvus's op must be gt/gte rule).
        if (Op is < WriteConditionOp.Gt or > WriteConditionOp.Gte)
        {
            throw new ArgumentException(
                "WriteCondition.Op must be set to Gt or Gte; Unspecified is not a valid comparison.", nameof(Op));
        }

        // Symmetric range guard for OnMissing (mirroring the Op guard): an out-of-range enum value must not
        // be cast onto the wire and left for the server to reject.
        if (OnMissing is < WriteConditionMissingRowPolicy.InsertIfMissing or > WriteConditionMissingRowPolicy.ErrorIfMissing)
        {
            throw new ArgumentException(
                "WriteCondition.OnMissing must be a valid MissingRowPolicy.", nameof(OnMissing));
        }

        return new Grpc.WriteCondition
        {
            Field = Field,
            Op = (Grpc.WriteCondition.Types.Op)(int)Op,
            OnMissing = (Grpc.WriteCondition.Types.MissingRowPolicy)(int)OnMissing
        };
    }
}

/// <summary>
/// The comparison applied by a <see cref="WriteCondition" /> between the incoming and the stored value of
/// the version column.
/// </summary>
public enum WriteConditionOp
{
    /// <summary>
    /// The comparison is unspecified.
    /// </summary>
    Unspecified = 0,

    /// <summary>
    /// The incoming value must be greater than the stored value (<c>incoming &gt; stored</c>).
    /// </summary>
    Gt = 1,

    /// <summary>
    /// The incoming value must be greater than or equal to the stored value (<c>incoming &gt;= stored</c>).
    /// </summary>
    Gte = 2
}

/// <summary>
/// The policy applied by a <see cref="WriteCondition" /> when no stored row matches the primary key.
/// </summary>
public enum WriteConditionMissingRowPolicy
{
    /// <summary>
    /// Insert the missing row using the existing insertion rules. This is the default, and can recreate
    /// deleted or expired rows.
    /// </summary>
    InsertIfMissing = 0,

    /// <summary>
    /// Skip the missing row without writing it.
    /// </summary>
    SkipIfMissing = 1,

    /// <summary>
    /// Reject missing rows during preparation; a retry can follow earlier commits.
    /// </summary>
    ErrorIfMissing = 2
}
