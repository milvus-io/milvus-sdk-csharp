using Grpc.Net.Client;
using Xunit;

using Milvus.Client.V2.Types;

namespace Milvus.Client.V2.Tests.Unit;

[Trait("Category", "Unit")]
public class MilvusClientV2ChannelOptionsTests
{
    [Fact]
    public void CreateDefaultChannelOptions_sets_2GB_message_size_caps()
    {
        GrpcChannelOptions options = MilvusClientV2.CreateDefaultChannelOptions(new ConnectConfig());

        Assert.Equal(int.MaxValue, options.MaxReceiveMessageSize);
        Assert.Equal(int.MaxValue, options.MaxSendMessageSize);
    }
}
