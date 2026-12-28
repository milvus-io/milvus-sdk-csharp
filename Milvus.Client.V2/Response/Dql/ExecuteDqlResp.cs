namespace Milvus.Client.V2.Responses.Dql;

/// <summary>
/// Represents the result of an <see cref="MilvusClientV2.ExecuteDqlAsync" /> batch: one
/// <see cref="DqlResult" /> per request, in the request's input order. Mirrors pymilvus's
/// <c>execute_dql</c> return value and the proto <c>ExecuteDQLResponse</c>.
/// </summary>
public sealed class ExecuteDqlResp
{
    private ExecuteDqlResp(IReadOnlyList<DqlResult> results)
    {
        Results = results;
    }

    /// <summary>
    /// The ordered results, one per request in the batch, each exposing <see cref="DqlResult.Ok" />,
    /// <see cref="DqlResult.Result" />, <see cref="DqlResult.Error" /> and <see cref="DqlResult.Unwrap" />.
    /// </summary>
    public IReadOnlyList<DqlResult> Results { get; }

    internal static ExecuteDqlResp FromGrpc(Grpc.ExecuteDQLResponse response, int requestCount)
    {
        if (response.Results.Count != requestCount)
        {
            throw new MilvusException(MilvusErrorCode.UnexpectedError,
                $"ExecuteDQL response result count mismatch: expected {requestCount}, got {response.Results.Count}.");
        }

        var results = new List<DqlResult>(response.Results.Count);
        foreach (Grpc.DQLResult item in response.Results)
        {
            results.Add(DqlResult.FromGrpc(item));
        }

        return new ExecuteDqlResp(results);
    }
}
