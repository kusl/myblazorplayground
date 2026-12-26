using MyBlazorPlayground.Data.Bridge;
using MyBlazorPlayground.Domain.Bridge;

namespace MyBlazorPlayground.Web.Bridge;

internal sealed class ChannelForm
{
    private const int KiB = 1024;
    private const long MiB = 1024 * 1024;

    public string? App { get; set; }

    public string? Name { get; set; }

    public string? Description { get; set; }

    public int MaxRecordKiB { get; set; } = 128;

    public int CapacityMiB { get; set; } = 256;

    public static ChannelForm From(BridgeChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return new ChannelForm
        {
            App = channel.App,
            Name = channel.Name,
            Description = channel.Description,
            MaxRecordKiB = channel.MaxRecordBytes / KiB,
            CapacityMiB = (int)(channel.CapacityBytes / MiB),
        };
    }

    public bool TryRead(string? app, string? name, out BridgeChannelEdit edit, out string? error)
    {
        app = (app ?? "").Trim();
        name = (name ?? "").Trim();
        var description = (Description ?? "").Trim();
        var maxRecordBytes = (long)MaxRecordKiB * KiB;
        var capacityBytes = CapacityMiB * MiB;
        error = BridgeRules.Validate(app, name, description, maxRecordBytes, capacityBytes);
        edit = error is null
            ? new BridgeChannelEdit(app, name, description, (int)maxRecordBytes, capacityBytes)
            : new BridgeChannelEdit("", "", "", 0, 0);
        return error is null;
    }
}
