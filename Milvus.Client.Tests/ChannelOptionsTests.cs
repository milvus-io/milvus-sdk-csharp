using Grpc.Net.Client;
using Xunit;

namespace Milvus.Client.Tests;

public class ChannelOptionsTests
{
    [Fact]
    public void CreateDefaultChannelOptions_sets_2GB_message_size_caps()
    {
        GrpcChannelOptions options = MilvusClient.CreateDefaultChannelOptions(loggerFactory: null);

        Assert.Equal(int.MaxValue, options.MaxReceiveMessageSize);
        Assert.Equal(int.MaxValue, options.MaxSendMessageSize);
    }
}
