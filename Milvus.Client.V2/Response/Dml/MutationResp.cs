using Milvus.Client.V2.Utils;

using Milvus.Client.V2.Types;

namespace Milvus.Client.V2.Responses.Dml;

/// <summary>
/// Represents the result of an insert, upsert or delete operation.
/// </summary>
public sealed class MutationResp
{
    private MutationResp(
        IReadOnlyList<long>? longIds, IReadOnlyList<string>? stringIds,
        long insertCount, long deleteCount, long upsertCount, ulong timestamp,
        IReadOnlyList<long>? successIndex, IReadOnlyList<long>? errorIndex, long cost, bool acknowledged)
    {
        LongIds = longIds;
        StringIds = stringIds;
        InsertCount = insertCount;
        DeleteCount = deleteCount;
        UpsertCount = upsertCount;
        Timestamp = timestamp;
        SuccessIndex = successIndex;
        ErrorIndex = errorIndex;
        Cost = cost;
        Acknowledged = acknowledged;
    }

    /// <summary>
    /// An empty mutation result, returned when a DML operation short-circuits (e.g. an insert or upsert with
    /// no rows), mirroring the Java SDK's empty insert/upsert response.
    /// </summary>
    internal static MutationResp Empty()
        => new(null, null, 0, 0, 0, 0, null, null, 0, false);

    internal static MutationResp FromGrpc(Grpc.MutationResult response)
    {
        IReadOnlyList<long>? longIds = null;
        IReadOnlyList<string>? stringIds = null;

        if (response.IDs?.IdFieldCase == Grpc.IDs.IdFieldOneofCase.IntId)
        {
            longIds = response.IDs.IntId.Data.ToList();
        }
        else if (response.IDs?.IdFieldCase == Grpc.IDs.IdFieldOneofCase.StrId)
        {
            stringIds = response.IDs.StrId.Data.ToList();
        }

        return new MutationResp(longIds, stringIds, response.InsertCnt, response.DeleteCnt, response.UpsertCnt,
            response.Timestamp,
            response.SuccIndex.Count > 0 ? response.SuccIndex.Select(x => (long)x).ToList() : null,
            response.ErrIndex.Count > 0 ? response.ErrIndex.Select(x => (long)x).ToList() : null,
            DqlConversions.GetReportValue(response.Status),
            response.Acknowledged);
    }

    /// <summary>
    /// The ids of the mutated rows when the primary key is an integer, or <c>null</c> for string keys.
    /// </summary>
    public IReadOnlyList<long>? LongIds { get; }

    /// <summary>
    /// The ids of the mutated rows when the primary key is a string, or <c>null</c> for integer keys.
    /// </summary>
    public IReadOnlyList<string>? StringIds { get; }

    /// <summary>
    /// The number of inserted rows.
    /// </summary>
    public long InsertCount { get; }

    /// <summary>
    /// The number of deleted rows.
    /// </summary>
    public long DeleteCount { get; }

    /// <summary>
    /// The number of upserted rows.
    /// </summary>
    public long UpsertCount { get; }

    /// <summary>
    /// The hybrid timestamp of the mutation, used by the <see cref="CollectionTsCache" /> for Session consistency.
    /// </summary>
    public ulong Timestamp { get; }

    /// <summary>
    /// The zero-based indexes of the rows that were successfully written, or <c>null</c> when the server
    /// reports no partial-failure information. For a fully successful insert/upsert this is typically
    /// <c>[0..rowCount-1]</c>. For a conditional upsert (a request with a <see cref="Requests.Dml.UpsertReq.WriteCondition" />),
    /// only the rows that pass the condition appear here, aligned with <see cref="LongIds" />/<see cref="StringIds" />;
    /// an all-skipped batch surfaces as <c>null</c> because protobuf repeated fields do not distinguish an empty
    /// list from an absent one — combine it with <see cref="UpsertCount" /> (0) to detect that case.
    /// </summary>
    public IReadOnlyList<long>? SuccessIndex { get; }

    /// <summary>
    /// The zero-based indexes of the rows that failed, or <c>null</c> when the server reports no
    /// partial-failure information. An empty-but-non-null list means all rows succeeded.
    /// </summary>
    public IReadOnlyList<long>? ErrorIndex { get; }

    /// <summary>
    /// The cost of the mutation in milliseconds, as reported by the server's <c>report_value</c> extra
    /// info, or 0 when the server does not report a cost.
    /// </summary>
    public long Cost { get; }

    /// <summary>
    /// Whether the mutation was acknowledged by the server, matching the V1 SDK's exposure of the proto
    /// <c>acknowledged</c> field. The current server does not populate the flag.
    /// </summary>
    public bool Acknowledged { get; }
}
