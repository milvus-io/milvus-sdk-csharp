using Xunit;

using Milvus.Client.V2;
using Milvus.Client.V2.Responses.Dql;

namespace Milvus.Client.V2.Tests.Unit.Response;

[Trait("Category", "Unit")]
public class ExecuteDqlRespTests
{
    private static readonly Grpc.Status OkStatus = new() { Code = 0, Reason = "Success" };

    [Fact]
    public void DqlResult_maps_success_status_without_search_to_error()
    {
        DqlResult result = DqlResult.FromGrpc(new Grpc.DQLResult { Status = OkStatus });

        Assert.False(result.Ok);
        Assert.Null(result.Result);
        Assert.NotNull(result.Error);
        Assert.Equal(MilvusErrorCode.UnexpectedError, result.Error!.ErrorCode);
    }

    [Fact]
    public void DqlResult_maps_null_status_to_error()
    {
        DqlResult result = DqlResult.FromGrpc(new Grpc.DQLResult());

        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
        Assert.Equal(MilvusErrorCode.UnexpectedError, result.Error!.ErrorCode);
    }

    [Fact]
    public void DqlResult_maps_non_success_status_to_milvus_exception()
    {
        DqlResult result = DqlResult.FromGrpc(new Grpc.DQLResult
        {
            Status = new Grpc.Status { Code = (int)MilvusErrorCode.CollectionNotFound, Reason = "coll not found" }
        });

        Assert.False(result.Ok);
        Assert.Equal(MilvusErrorCode.CollectionNotFound, result.Error!.ErrorCode);
        Assert.Contains("coll not found", result.Error.Message);
    }

    [Fact]
    public void DqlResult_applies_legacy_error_code_fallback()
    {
#pragma warning disable CS0612 // ErrorCode is [deprecated] but exercised for the pre-2.4 server fallback.
        DqlResult result = DqlResult.FromGrpc(new Grpc.DQLResult
        {
            Status = new Grpc.Status { ErrorCode = Grpc.ErrorCode.CollectionNotExists, Reason = "legacy" }
        });

        Assert.False(result.Ok);
        Assert.Equal((MilvusErrorCode)(int)Grpc.ErrorCode.CollectionNotExists, result.Error!.ErrorCode);
#pragma warning restore CS0612
    }

    [Fact]
    public void ExecuteDqlResp_rejects_result_count_mismatch()
    {
        var response = new Grpc.ExecuteDQLResponse();
        response.Results.Add(new Grpc.DQLResult { Status = OkStatus });

        MilvusException ex = Assert.Throws<MilvusException>(() => ExecuteDqlResp.FromGrpc(response, requestCount: 2));
        Assert.Equal(MilvusErrorCode.UnexpectedError, ex.ErrorCode);
    }
}
