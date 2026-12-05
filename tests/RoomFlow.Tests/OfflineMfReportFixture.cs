using System.Text.Json;

namespace RoomFlow.Tests;

// Synthetic evidence only. Does not construct or call a native codec/supervisor.
internal static class OfflineMfReportFixture
{
    public static string Source => new('B', 40);
    public static Dictionary<string, object?> Cycle(int index) => new()
    {
        ["cycle"] = index, ["rate"] = 44100, ["channels"] = 2, ["bits"] = 16, ["asc"] = "1210",
        ["inputFrames"] = 122880, ["accessUnits"] = 121, ["encodedBytes"] = 20000, ["encodedFrames"] = 123904,
        ["encoderDrainUnits"] = 2, ["decodedFrames"] = 123904, ["decoderDrainFrames"] = 1024,
        ["encodedFirstTime"] = -232199L, ["encodedEndTime"] = -232199L + 123904L * 10_000_000 / 44100,
        ["decodedFirstTime"] = 0L, ["decodedEndTime"] = 123904L * 10_000_000 / 44100,
        ["leftSupport"] = 121792, ["rightSupport"] = 121792, ["missingLeft"] = 1088, ["missingRight"] = 1088,
        ["unmatchedLeft"] = 2112, ["unmatchedRight"] = 2112, ["leftCorrelation"] = .95, ["rightCorrelation"] = .94,
        ["crossLeft"] = .05, ["crossRight"] = .06, ["leftLag"] = 2112, ["rightLag"] = 2112, ["candidateCriteriaPassed"] = true
    };

    public static Dictionary<string, object?> Report(params Dictionary<string, object?>[] cycles) => new()
    {
        ["version"] = 2, ["mode"] = "OfflineMf", ["source"] = Source, ["codecSucceeded"] = true,
        ["lifecycles"] = cycles.Length == 0 ? new[] { Cycle(0), Cycle(1), Cycle(2) } : cycles, ["audioQualified"] = false
    };

    public static byte[] Bytes(Dictionary<string, object?>? report = null) => JsonSerializer.SerializeToUtf8Bytes(report ?? Report());
}
