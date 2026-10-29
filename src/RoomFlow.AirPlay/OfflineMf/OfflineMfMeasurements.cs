using System.Text.Json;

namespace RoomFlow.AirPlay.OfflineMf;

// Untrusted bounded helper reports; these checks do not qualify the installed codec.
public static class OfflineMfMeasurements
{
    public const int Version = 2;
    public const int LifecycleCount = 3;

    public static void Validate(ReadOnlyMemory<byte> bytes, string source, int inputFrames)
    {
        if (bytes.IsEmpty || bytes.Length > 4096 || inputFrames is <= 0 or > OfflinePcmWindow.MaximumInputBytes / 4 || inputFrames % 1024 != 0) throw Invalid();
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.GetProperty("version").GetInt32() != Version || root.GetProperty("mode").GetString() != "OfflineMf" ||
                root.GetProperty("source").GetString() != source || root.GetProperty("audioQualified").GetBoolean()) throw Invalid();
            if (!root.GetProperty("codecSucceeded").GetBoolean())
            {
                Keys(root, ["version", "mode", "source", "codecSucceeded", "cycle", "errorStage", "hresult", "shutdownHresult", "failedCycleMetrics", "audioQualified"]);
                int cycle = root.GetProperty("cycle").GetInt32();
                string? stage = root.GetProperty("errorStage").GetString();
                if (cycle is < 0 or >= LifecycleCount || stage is not ("Input" or "EncoderInit" or "Encode" or "EncoderDrain" or "DecoderInit" or "Decode" or "DecoderDrain" or "EncodedCapacity" or "FrameAccounting" or "PlatformShutdown" or "Metrics")) throw Invalid();
                int? hresult = NullableInt(root.GetProperty("hresult")), shutdown = NullableInt(root.GetProperty("shutdownHresult"));
                if (hresult is >= 0 || shutdown is >= 0 || (stage == "PlatformShutdown" && (hresult is not null || shutdown is null))) throw Invalid();
                var metrics = root.GetProperty("failedCycleMetrics");
                if (stage == "Metrics")
                {
                    if (hresult is not null || metrics.ValueKind != JsonValueKind.Object || ValidateCycle(metrics, cycle, inputFrames, false)) throw Invalid();
                }
                else if (metrics.ValueKind != JsonValueKind.Null) throw Invalid();
                throw new OfflineMfCodecException(stage, hresult, shutdown, cycle, stage == "Metrics" ? metrics.GetRawText() : null);
            }
            Keys(root, ["version", "mode", "source", "codecSucceeded", "lifecycles", "audioQualified"]);
            var cycles = root.GetProperty("lifecycles");
            if (cycles.ValueKind != JsonValueKind.Array || cycles.GetArrayLength() != LifecycleCount) throw Invalid();
            int index = 0;
            foreach (var cycle in cycles.EnumerateArray()) ValidateCycle(cycle, index++, inputFrames);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException) { throw Invalid(); }
    }

    private static bool ValidateCycle(JsonElement r, int index, int inputFrames, bool requirePass = true)
    {
        Keys(r, ["cycle", "rate", "channels", "bits", "asc", "inputFrames", "accessUnits", "encodedBytes", "encodedFrames", "encoderDrainUnits",
            "decodedFrames", "decoderDrainFrames", "encodedFirstTime", "encodedEndTime", "decodedFirstTime", "decodedEndTime", "leftSupport", "rightSupport",
            "missingLeft", "missingRight", "unmatchedLeft", "unmatchedRight", "leftCorrelation", "rightCorrelation", "crossLeft", "crossRight", "leftLag", "rightLag", "candidateCriteriaPassed"]);
        int units = r.GetProperty("accessUnits").GetInt32(), encodedFrames = r.GetProperty("encodedFrames").GetInt32(), decoded = r.GetProperty("decodedFrames").GetInt32();
        if (r.GetProperty("cycle").GetInt32() != index || r.GetProperty("rate").GetInt32() != 44100 || r.GetProperty("channels").GetInt32() != 2 ||
            r.GetProperty("bits").GetInt32() != 16 || r.GetProperty("asc").GetString() != "1210" || r.GetProperty("inputFrames").GetInt32() != inputFrames ||
            units is <= 0 or > 128 || r.GetProperty("encodedBytes").GetInt32() is <= 0 or > 8 * 1024 * 1024 ||
            encodedFrames != units * 1024 || decoded is <= 0 or > 262144 ||
            r.GetProperty("encoderDrainUnits").GetInt32() < 0 || r.GetProperty("encoderDrainUnits").GetInt32() > units ||
            r.GetProperty("decoderDrainFrames").GetInt32() < 0 || r.GetProperty("decoderDrainFrames").GetInt32() > decoded) throw Invalid();
        CheckTime(r, "encoded", encodedFrames); CheckTime(r, "decoded", decoded);
        double left = r.GetProperty("leftCorrelation").GetDouble(), right = r.GetProperty("rightCorrelation").GetDouble(),
            crossLeft = r.GetProperty("crossLeft").GetDouble(), crossRight = r.GetProperty("crossRight").GetDouble();
        int lagLeft = r.GetProperty("leftLag").GetInt32(), lagRight = r.GetProperty("rightLag").GetInt32();
        if (new[] { left, right, crossLeft, crossRight }.Any(v => !double.IsFinite(v) || Math.Abs(v) > 1) ||
            lagLeft is < -8192 or > 8192 || lagRight is < -8192 or > 8192) throw Invalid();
        int supportLeft = Support(inputFrames, decoded, lagLeft), supportRight = Support(inputFrames, decoded, lagRight);
        if (r.GetProperty("leftSupport").GetInt32() != supportLeft || r.GetProperty("rightSupport").GetInt32() != supportRight ||
            r.GetProperty("missingLeft").GetInt32() != inputFrames - supportLeft || r.GetProperty("missingRight").GetInt32() != inputFrames - supportRight ||
            r.GetProperty("unmatchedLeft").GetInt32() != decoded - supportLeft || r.GetProperty("unmatchedRight").GetInt32() != decoded - supportRight) throw Invalid();
        bool measured = left >= .80 && right >= .80 && left - Math.Abs(crossLeft) >= .20 &&
            right - Math.Abs(crossRight) >= .20 && Math.Abs(lagLeft - lagRight) <= 1 && decoded + 8192 >= inputFrames && decoded <= inputFrames + 16384 &&
            Math.Min(supportLeft, supportRight) >= Math.Max(1024, Math.Min(inputFrames, decoded) / 2);
        bool claimed = r.GetProperty("candidateCriteriaPassed").GetBoolean();
        if (requirePass && (!claimed || !measured)) throw new OfflineMfCodecException("Metrics", null, cycleIndex: index);
        if (!requirePass && claimed != measured) throw Invalid();
        return measured;
    }

    private static int Support(int input, int decoded, int lag) => Math.Max(0, Math.Min(input, decoded - lag) - Math.Max(0, -lag));
    private static void CheckTime(JsonElement cycle, string prefix, int frames)
    {
        long first = cycle.GetProperty(prefix + "FirstTime").GetInt64(), end = cycle.GetProperty(prefix + "EndTime").GetInt64();
        long span = checked(end - first), expected = frames * 10_000_000L / 44100;
        if (span <= 0 || Math.Abs(checked(span - expected)) > 2) throw Invalid();
    }
    private static int? NullableInt(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetInt32();
    private static void Keys(JsonElement value, string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in value.EnumerateObject()) if (!keys.Add(p.Name)) throw Invalid();
        if (!keys.SetEquals(expected)) throw Invalid();
    }
    private static InvalidDataException Invalid() => new("Offline MF measurements rejected.");
}
