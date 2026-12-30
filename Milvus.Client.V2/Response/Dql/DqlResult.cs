using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Responses.Dql;

/// <summary>
/// The result or error at the corresponding position of an <see cref="ExecuteDqlResp" /> batch, mirroring
/// pymilvus's <c>DQLResult</c>.
/// </summary>
public sealed class DqlResult
{
    private DqlResult(SearchResp? result, MilvusException? error)
    {
        Result = result;
        Error = error;
    }

    /// <summary>
    /// Whether the server completed this item successfully, including an empty hit set.
    /// </summary>
    public bool Ok => Error is null;

    /// <summary>
    /// The item's search result, or <c>null</c> when <see cref="Error" /> is set.
    /// </summary>
    public SearchResp? Result { get; }

    /// <summary>
    /// The item's error, or <c>null</c> when the item succeeded.
    /// </summary>
    public MilvusException? Error { get; }

    /// <summary>
    /// Returns this item's <see cref="Result" /> or raises its original <see cref="Error" />.
    /// </summary>
    public SearchResp Unwrap()
        => Error is not null ? throw Error : Result!;

    internal static DqlResult FromGrpc(Grpc.DQLResult item)
    {
        if (item.Status is { } status && MilvusException.IsSuccessful(status))
        {
            if (item.ResultCase == Grpc.DQLResult.ResultOneofCase.Search)
            {
                return new DqlResult(SearchResp.FromGrpc(item.Search), null);
            }

            return new DqlResult(null, new MilvusException(MilvusErrorCode.UnexpectedError,
                "ExecuteDQL item reported a successful status but carried no search result."));
        }

        return new DqlResult(null, MilvusException.FromStatus(item.Status));
    }
}
