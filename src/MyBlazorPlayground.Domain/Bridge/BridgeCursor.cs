using System.Globalization;

namespace MyBlazorPlayground.Domain.Bridge;

public readonly record struct BridgeCursor(Guid Epoch, long Seq)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Epoch:N}.{Seq}");

    public static bool TryParse(string? value, out BridgeCursor cursor)
    {
        cursor = default;
        var dot = value?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (dot < 0
            || !Guid.TryParseExact(value.AsSpan(0, dot), "N", out var epoch)
            || !long.TryParse(value.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var seq))
        {
            return false;
        }

        cursor = new BridgeCursor(epoch, seq);
        return true;
    }
}
