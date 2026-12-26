namespace MyBlazorPlayground.Web.Bridge;

internal sealed class BridgeOptions
{
    public const string SectionName = "Bridge";

    public int MaxRequestBytes { get; set; } = 16 * 1024 * 1024;

    public int MaxPushRecords { get; set; } = 500;

    public int MaxPullRecords { get; set; } = 500;

    public int DefaultPullRecords { get; set; } = 200;

    public int MaxPullBytes { get; set; } = 8 * 1024 * 1024;

    public long UploadBytesPerClient { get; set; } = 64L * 1024 * 1024;

    public long UploadBytesPerClientPerHour { get; set; } = 64L * 1024 * 1024;

    public bool IsValid() =>
        MaxRequestBytes is >= 64 * 1024 and <= 95 * 1024 * 1024
        && MaxPushRecords is >= 1 and <= 5000
        && MaxPullRecords is >= 1 and <= 5000
        && DefaultPullRecords >= 1
        && DefaultPullRecords <= MaxPullRecords
        && MaxPullBytes is >= 64 * 1024 and <= 64 * 1024 * 1024
        && UploadBytesPerClient >= MaxRequestBytes
        && UploadBytesPerClientPerHour >= 1024 * 1024;
}
