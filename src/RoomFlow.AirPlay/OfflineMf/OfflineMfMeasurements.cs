using System.Text.Json;

namespace RoomFlow.AirPlay.OfflineMf;

public static class OfflineMfMeasurements
{
    public static void Validate(ReadOnlyMemory<byte> bytes, string source, int inputFrames)
    {
        if (bytes.IsEmpty || bytes.Length > 4096) throw Invalid();
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 }); var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) throw Invalid();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in r.EnumerateObject()) if (!keys.Add(p.Name)) throw Invalid();
            if (r.GetProperty("version").GetInt32() != 1 || r.GetProperty("mode").GetString() != "OfflineMf" ||
                r.GetProperty("source").GetString() != source || r.GetProperty("audioQualified").GetBoolean()) throw Invalid();
            if (!r.GetProperty("codecSucceeded").GetBoolean())
            {
                if (!keys.SetEquals(["version","mode","source","codecSucceeded","errorStage","hresult","shutdownHresult","audioQualified"])) throw Invalid();
                string? stage = r.GetProperty("errorStage").GetString();
                if (stage is not ("Input" or "EncoderInit" or "Encode" or "EncoderDrain" or "DecoderInit" or "Decode" or "DecoderDrain" or "EncodedCapacity" or "PlatformShutdown")) throw Invalid();
                int? hresult = r.GetProperty("hresult").ValueKind == JsonValueKind.Null ? null : r.GetProperty("hresult").GetInt32();
                int? shutdown = r.GetProperty("shutdownHresult").ValueKind == JsonValueKind.Null ? null : r.GetProperty("shutdownHresult").GetInt32();
                if (hresult is >= 0 || shutdown is >= 0 || (stage == "PlatformShutdown" && (hresult is not null || shutdown is null))) throw Invalid();
                throw new OfflineMfCodecException(stage, hresult, shutdown);
            }
            if (!keys.SetEquals(["version","mode","source","codecSucceeded","rate","channels","bits","asc","inputFrames","accessUnits","encodedBytes","decodedFrames","leftCorrelation","rightCorrelation","crossLeft","crossRight","leftLag","rightLag","candidateCriteriaPassed","audioQualified"])) throw Invalid();
            if (r.GetProperty("rate").GetInt32() != 44100 || r.GetProperty("channels").GetInt32() != 2 || r.GetProperty("bits").GetInt32() != 16 ||
                r.GetProperty("asc").GetString() != "1210" || r.GetProperty("inputFrames").GetInt32() != inputFrames ||
                r.GetProperty("accessUnits").GetInt32() is <= 0 or > 128 || r.GetProperty("encodedBytes").GetInt32() is <= 0 or > 8 * 1024 * 1024) throw Invalid();
            double left = r.GetProperty("leftCorrelation").GetDouble(), right = r.GetProperty("rightCorrelation").GetDouble(),
                crossLeft = r.GetProperty("crossLeft").GetDouble(), crossRight = r.GetProperty("crossRight").GetDouble();
            int lagLeft = r.GetProperty("leftLag").GetInt32(), lagRight = r.GetProperty("rightLag").GetInt32(), decoded = r.GetProperty("decodedFrames").GetInt32();
            if (new[] { left, right, crossLeft, crossRight }.Any(v => !double.IsFinite(v) || Math.Abs(v) > 1) ||
                lagLeft is < -8192 or > 8192 || lagRight is < -8192 or > 8192 || decoded < 0 || decoded > 262144) throw Invalid();
            if (!r.GetProperty("candidateCriteriaPassed").GetBoolean() || left < .80 || right < .80 || left - Math.Abs(crossLeft) < .20 ||
                right - Math.Abs(crossRight) < .20 || Math.Abs(lagLeft - lagRight) > 1 || decoded + 8192 < inputFrames || decoded > inputFrames + 16384)
                throw new OfflineMfCodecException("Metrics", null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException) { throw Invalid(); }
    }
    private static InvalidDataException Invalid() => new("Offline MF measurements rejected.");
}
