namespace MyBlazorPlayground.Data.Bridge;

public interface IBridgeRelay
{
    Task<IReadOnlyList<BridgeChannel>> ListAsync(CancellationToken cancellationToken = default);

    Task<BridgeChannel?> FindAsync(string app, string name, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BridgeRecord>> ReadAsync(Guid channelId, long afterSeq, int limit, long maxBytes, CancellationToken cancellationToken = default);

    Task<byte[]?> OpenAsync(Guid channelId, byte[] id, CancellationToken cancellationToken = default);

    Task<BridgePushResult?> PushAsync(Guid channelId, IReadOnlyList<byte[]> records, CancellationToken cancellationToken = default);
}
