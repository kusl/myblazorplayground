using System.Security.Cryptography;

namespace MyBlazorPlayground.Domain.Bridge;

public static class BridgeRules
{
    public const int IdBytes = 32;
    public const int MaxNameLength = 40;
    public const int MaxDescriptionLength = 300;
    public const int RecordOverheadBytes = 256;
    public const int MinRecordLimit = 1024;
    public const int MaxRecordLimit = 4 * 1024 * 1024;
    public const long MaxCapacity = 64L * 1024 * 1024 * 1024;

    public static bool IsName(string? value) =>
        value is { Length: > 0 and <= MaxNameLength }
        && value[0] != '-'
        && value[^1] != '-'
        && value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    public static byte[] IdOf(ReadOnlySpan<byte> data) => SHA256.HashData(data);

    public static string FormatId(ReadOnlySpan<byte> id) => Convert.ToHexStringLower(id);

    public static bool TryParseId(string? value, out byte[] id)
    {
        id = [];
        if (value is not { Length: IdBytes * 2 } || !value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            return false;
        }

        id = Convert.FromHexString(value);
        return true;
    }

    public static long Cost(long size) => size + RecordOverheadBytes;

    public static string? Validate(string? app, string? name, string? description, long maxRecordBytes, long capacityBytes)
    {
        if (!IsName(app) || !IsName(name))
        {
            return $"App and channel names are 1 to {MaxNameLength} lowercase letters, digits and dashes, and do not start or end with a dash.";
        }

        if ((description ?? "").Length > MaxDescriptionLength)
        {
            return $"A description is at most {MaxDescriptionLength} characters.";
        }

        if (maxRecordBytes is < MinRecordLimit or > MaxRecordLimit)
        {
            return "A record limit is between 1 KiB and 4 MiB.";
        }

        return capacityBytes < Cost(maxRecordBytes) || capacityBytes > MaxCapacity
            ? "A channel's capacity must hold at least one record of the largest size, and is at most 64 GiB."
            : null;
    }
}
