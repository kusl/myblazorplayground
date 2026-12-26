using MyBlazorPlayground.Data.Bridge;
using MyBlazorPlayground.Domain.Bridge;

namespace MyBlazorPlayground.Web.Tests.Bridge;

internal sealed class MemoryRelay : IBridgeRelay
{
    private readonly List<BridgeRecord> _records = [];

    public Guid ChannelId { get; } = Guid.NewGuid();

    public Guid Epoch { get; set; } = Guid.NewGuid();

    public bool Enabled { get; set; } = true;

    public Exception? Failure { get; set; }

    public Task<IReadOnlyList<BridgeChannel>> ListAsync(CancellationToken cancellationToken = default) =>
        Failure is null ? Task.FromResult<IReadOnlyList<BridgeChannel>>([Channel()]) : Task.FromException<IReadOnlyList<BridgeChannel>>(Failure);

    public Task<BridgeChannel?> FindAsync(string app, string name, CancellationToken cancellationToken = default) =>
        Task.FromResult((app, name) == ("app", "records") ? Channel() : null);

    public Task<IReadOnlyList<BridgeRecord>> ReadAsync(Guid channelId, long afterSeq, int limit, long maxBytes, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BridgeRecord>>(_records.Where(record => record.Seq > afterSeq).Take(limit).ToList());

    public Task<byte[]?> OpenAsync(Guid channelId, byte[] id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_records.FirstOrDefault(record => record.Id.AsSpan().SequenceEqual(id))?.Data);

    public Task<BridgePushResult?> PushAsync(Guid channelId, IReadOnlyList<byte[]> records, CancellationToken cancellationToken = default)
    {
        var outcomes = new List<BridgePushOutcome>();
        foreach (var data in records)
        {
            var id = BridgeRules.IdOf(data);
            if (_records.Any(record => record.Id.AsSpan().SequenceEqual(id)))
            {
                outcomes.Add(BridgePushOutcome.Known);
                continue;
            }

            _records.Add(new BridgeRecord { Seq = _records.Count + 1, Id = id, Data = data });
            outcomes.Add(BridgePushOutcome.Stored);
        }

        return Task.FromResult<BridgePushResult?>(new BridgePushResult(Epoch, outcomes));
    }

    private BridgeChannel Channel() => new()
    {
        Id = ChannelId,
        App = "app",
        Name = "records",
        Epoch = Epoch,
        Enabled = Enabled,
        MaxRecordBytes = 1024,
        CapacityBytes = 1024 * 1024,
        LastSeq = _records.Count,
        RecordCount = _records.Count,
    };
}
