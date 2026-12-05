using System.Globalization;
namespace RoomFlow.Core;

// Session activity and relay availability may change while preparing a receiver.
public static class ReceiverStatusFlags
{
    public const uint ReceiverSessionIsActive = 1u << 17;
    public const uint DeviceSupportsRelay = 1u << 11;
    public static uint PreparationValue(uint flags) => flags & ~(ReceiverSessionIsActive | DeviceSupportsRelay);
    public static bool TryParse(string? text, out uint flags)
    {
        flags = 0;
        if (text is null) return true;
        if (text.StartsWith("0x",StringComparison.OrdinalIgnoreCase)) text=text[2..];
        return text.Length is >0 and <=8 && uint.TryParse(text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out flags);
    }
    // Preserve property presence and malformed values; only valid sf/flags
    // numbers get the same narrow comparison used by authentication policy.
    public static string ComparisonValue(string key,string value) =>
        (key.Equals("sf",StringComparison.OrdinalIgnoreCase) || key.Equals("flags",StringComparison.OrdinalIgnoreCase)) && TryParse(value,out uint flags)
            ? PreparationValue(flags).ToString("X8",CultureInfo.InvariantCulture) : value;
}
