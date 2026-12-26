namespace MyBlazorPlayground.Data.Bridge;

public sealed class BridgeChannel
{
    public Guid Id { get; init; }

    public string App { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public Guid Epoch { get; init; }

    public bool Enabled { get; init; }

    public int MaxRecordBytes { get; init; }

    public long CapacityBytes { get; init; }

    public long LastSeq { get; init; }

    public long RecordCount { get; init; }

    public long UsedBytes { get; init; }

    public string Path => $"{App}/{Name}";
}

public sealed class BridgeRecord
{
    public long Seq { get; init; }

    public byte[] Id { get; init; } = [];

    public byte[] Data { get; init; } = [];
}

public sealed class BridgeRecordSummary
{
    public long Seq { get; init; }

    public byte[] Id { get; init; } = [];

    public int Size { get; init; }

    public DateTime ReceivedAt { get; init; }
}

public sealed class BridgeRemoval
{
    public byte[] Id { get; init; } = [];

    public DateTime RemovedAt { get; init; }

    public string? RemovedByName { get; init; }
}

public sealed record BridgeChannelEdit(string App, string Name, string Description, int MaxRecordBytes, long CapacityBytes);

public enum BridgePushOutcome
{
    Stored,
    Known,
    Removed,
    Empty,
    TooLarge,
}

public sealed record BridgePushResult(Guid Epoch, IReadOnlyList<BridgePushOutcome> Outcomes);
