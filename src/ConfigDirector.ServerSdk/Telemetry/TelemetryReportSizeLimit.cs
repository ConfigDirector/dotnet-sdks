using System.Globalization;

namespace ConfigDirector.Telemetry;

internal readonly record struct DroppedCounts(int Evaluations, int CapturedContexts);

internal interface ITelemetryReportWriter
{
    byte[] EvaluationJsonOf(AggregatedEvent evaluation);

    byte[] CapturedContextJsonOf(Context capturedContext);

    byte[] BodyHolding(
        IReadOnlyList<byte[]> evaluationsJson, IReadOnlyList<byte[]> capturedContextsJson, DroppedCounts dropped);
}

internal abstract record BoundedTelemetryReport(byte[] Body)
{
    internal sealed record Whole(byte[] Body) : BoundedTelemetryReport(Body);

    internal sealed record WithEntriesLeftOut(byte[] Body, int EvaluationsLeftOut, int CapturedContextsLeftOut)
        : BoundedTelemetryReport(Body);
}

internal static class TelemetryReportSizeLimit
{
    internal const int Bytes = 10_485_760;

    private const int EntrySeparatorByteCount = 1;

    internal static BoundedTelemetryReport Bound(
        IReadOnlyList<AggregatedEvent> evaluations,
        IReadOnlyList<Context> capturedContexts,
        DroppedCounts droppedByTheQueues,
        ITelemetryReportWriter writer)
    {
        var bytesAroundTheCounts = writer.BodyHolding([], [], droppedByTheQueues).Length
            - DigitsOf(droppedByTheQueues.Evaluations)
            - DigitsOf(droppedByTheQueues.CapturedContexts);

        var evaluationsFitting = LongestPrefixFitting(
            evaluations,
            writer.EvaluationJsonOf,
            evaluation => evaluation.Count,
            evaluationsLeftOut => bytesAroundTheCounts
                + DigitsOf(droppedByTheQueues.Evaluations + evaluationsLeftOut)
                + DigitsOf(droppedByTheQueues.CapturedContexts + capturedContexts.Count));
        var evaluationsLeftOut = evaluations
            .Skip(evaluationsFitting.EntriesJson.Count)
            .Sum(evaluation => evaluation.Count);
        var everyEvaluationFits = evaluationsLeftOut == 0;
        var capturedContextsFitting = everyEvaluationFits
            ? LongestPrefixFitting(
                capturedContexts,
                writer.CapturedContextJsonOf,
                _ => 1,
                capturedContextsLeftOut => bytesAroundTheCounts
                    + DigitsOf(droppedByTheQueues.Evaluations)
                    + DigitsOf(droppedByTheQueues.CapturedContexts + capturedContextsLeftOut)
                    + evaluationsFitting.ByteCount)
            : FittingPrefix.NoEntries;
        var capturedContextsLeftOut = capturedContexts.Count - capturedContextsFitting.EntriesJson.Count;

        var body = writer.BodyHolding(
            evaluationsFitting.EntriesJson,
            capturedContextsFitting.EntriesJson,
            new DroppedCounts(
                droppedByTheQueues.Evaluations + evaluationsLeftOut,
                droppedByTheQueues.CapturedContexts + capturedContextsLeftOut));
        return everyEvaluationFits && capturedContextsLeftOut == 0
            ? new BoundedTelemetryReport.Whole(body)
            : new BoundedTelemetryReport.WithEntriesLeftOut(body, evaluationsLeftOut, capturedContextsLeftOut);
    }

    private static FittingPrefix LongestPrefixFitting<TEntry>(
        IReadOnlyList<TEntry> entries,
        Func<TEntry, byte[]> jsonOf,
        Func<TEntry, int> eventsStoodForBy,
        Func<int, int> bytesAroundThePrefix)
    {
        var entriesJson = new List<byte[]>();
        var prefixByteCount = 0;
        var stoodForByTheRest = entries.Sum(eventsStoodForBy);
        foreach (var entry in entries)
        {
            var entryJson = jsonOf(entry);
            var separatorByteCount = entriesJson.Count == 0 ? 0 : EntrySeparatorByteCount;
            var entryByteCount = separatorByteCount + entryJson.Length;
            var stoodForByTheRestIfKept = stoodForByTheRest - eventsStoodForBy(entry);
            var reportByteCountIfKept =
                bytesAroundThePrefix(stoodForByTheRestIfKept) + prefixByteCount + entryByteCount;
            if (reportByteCountIfKept > Bytes)
            {
                break;
            }

            entriesJson.Add(entryJson);
            prefixByteCount += entryByteCount;
            stoodForByTheRest = stoodForByTheRestIfKept;
        }

        return new FittingPrefix(entriesJson, prefixByteCount);
    }

    private static int DigitsOf(int count) => count.ToString(CultureInfo.InvariantCulture).Length;

    private sealed record FittingPrefix(IReadOnlyList<byte[]> EntriesJson, int ByteCount)
    {
        internal static FittingPrefix NoEntries { get; } = new([], 0);
    }
}
