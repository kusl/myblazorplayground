using System.Text.Json;
using System.Text.Json.Serialization;
using MyBlazorPlayground.Data.Bridge;
using MyBlazorPlayground.Domain.Bridge;

namespace MyBlazorPlayground.Web.Bridge;

internal sealed record BridgeInfo(string Protocol, int Version, string Server, string Source, string Guide, string OpenApi, BridgeLimits Limits, IReadOnlyList<BridgeChannelInfo> Channels);

internal sealed record BridgeLimits(int MaxRequestBytes, int MaxPushRecords, int MaxPullRecords, int DefaultPullRecords, int MaxPullBytes, long UploadBytesPerClient, long UploadBytesPerClientPerHour);

internal sealed record BridgeChannelInfo(string App, string Channel, string Description, Guid Epoch, string Cursor, long Records, long UsedBytes, long CapacityBytes, int MaxRecordBytes);

internal sealed record BridgePage(Guid Epoch, bool Reset, IReadOnlyList<BridgePageRecord> Records, string Cursor, bool More);

internal sealed record BridgePageRecord(string Id, byte[] Data);

internal sealed record BridgePushRequest(IReadOnlyList<byte[]?>? Records);

internal sealed record BridgePushResponse(Guid Epoch, IReadOnlyList<BridgePushItem> Results);

internal sealed record BridgePushItem(string Id, string Status);

internal sealed record BridgeError(string Error, string Message);

internal static class BridgeContract
{
    public const string Protocol = "opaque-record-bridge";
    public const int Version = 1;
    public const string Root = "/bridge/v1";
    public const string GuidePath = "/bridge/client.md";
    public const string OpenApiPath = "/bridge/openapi.json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Status(BridgePushOutcome outcome) => outcome switch
    {
        BridgePushOutcome.Stored => "stored",
        BridgePushOutcome.Known => "known",
        BridgePushOutcome.Removed => "removed",
        BridgePushOutcome.Empty => "empty",
        BridgePushOutcome.TooLarge => "too_large",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    public static BridgeChannelInfo Describe(BridgeChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return new BridgeChannelInfo(
            channel.App,
            channel.Name,
            channel.Description,
            channel.Epoch,
            new BridgeCursor(channel.Epoch, channel.LastSeq).ToString(),
            channel.RecordCount,
            channel.UsedBytes,
            channel.CapacityBytes,
            channel.MaxRecordBytes);
    }
}
