using Microsoft.Extensions.Options;

namespace MyBlazorPlayground.Web.Bridge;

internal sealed class BridgeUploads(IOptions<BridgeOptions> options, TimeProvider time)
{
    private readonly KeyedTokenBuckets _buckets = new(options.Value.UploadBytesPerClient, options.Value.UploadBytesPerClientPerHour / 3600d, time);

    public bool TryTake(string client, long bytes) => _buckets.TryTake(client, bytes);
}
