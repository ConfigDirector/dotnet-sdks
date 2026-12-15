using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ConfigDirector.Transport;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Telemetry;

// Sends a batch of events to ConfigDirector. Telemetry is best-effort background work, so a
// request that fails is reported back rather than thrown.
internal sealed class HttpEventReporter : IAsyncDisposable
{
    private const string Path = "server/telemetry/v1";

    private static readonly IReadOnlyDictionary<string, TraitValue> EmptyMembers =
        new Dictionary<string, TraitValue>(StringComparer.Ordinal);

    // Telemetry waits a good deal less than a transport does before giving up, and lets the next
    // flush carry the events instead. Nothing here streams, so bounding the whole exchange is
    // what is wanted.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly string _serverSdkKey;
    private readonly Uri _url;
    private readonly SdkIdentity _identity;
    private readonly Metadata? _metadata;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly ILogger _logger;
    private readonly HttpClient _http = Transports.BuildHttpClient(RequestTimeout);

    internal HttpEventReporter(
        string serverSdkKey, Uri baseUrl, SdkIdentity identity, Metadata? metadata, ILoggerFactory loggerFactory)
    {
        _serverSdkKey = serverSdkKey;
        _url = Transports.Resolve(baseUrl, Path);
        _identity = identity;
        _metadata = metadata;
        _headers = Transports.RequestHeaders(identity);
        _logger = loggerFactory.CreateLogger<HttpEventReporter>();
    }

    internal async Task<TelemetryReportOutcome> ReportAsync(EventReport report, CancellationToken cancellationToken)
    {
        if (report.IsEmpty)
        {
            return new TelemetryReportOutcome.NothingToReport();
        }

        return await SendAsync(BoundedBodyOf(report), cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return default;
    }

    private async Task<TelemetryReportOutcome> SendAsync(byte[] body, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _url)
            {
                Content = Transports.JsonBody(body),
            };

            foreach (var header in _headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return OutcomeOfAnAnsweredReport((int)response.StatusCode);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException
            && !cancellationToken.IsCancellationRequested)
        {
            Log.SendFailed(_logger, error);
            return new TelemetryReportOutcome.AnotherFailure();
        }
    }

    private TelemetryReportOutcome OutcomeOfAnAnsweredReport(int status)
    {
        var outcome = TelemetryReportOutcome.OfAnAnsweredReport(status);
        switch (outcome)
        {
            case TelemetryReportOutcome.Accepted:
                Log.Sent(_logger, null);
                break;
            case TelemetryReportOutcome.AnotherFailure:
                Log.Discarded(_logger, status, null);
                break;
            case TelemetryReportOutcome.Rejected:
                break;
        }

        return outcome;
    }

    internal static long SdkServerByteCountOfTraits(TraitCollection traits)
    {
        using var counter = new JsonByteCounter();
        using (var json = new Utf8JsonWriter(counter, TelemetryWire.ReportWriterOptions))
        {
            WriteTraits(json, traits);
        }

        return counter.SdkServerByteCount;
    }

    private byte[] BoundedBodyOf(EventReport report)
    {
        var boundedReport = TelemetryReportSizeLimit.Bound(
            report.Evaluations,
            report.Contexts,
            new DroppedCounts(report.DroppedEvaluations, report.DroppedContexts),
            new EventReportWriter(_serverSdkKey, _identity, _metadata, report));
        switch (boundedReport)
        {
            case BoundedTelemetryReport.Whole:
                return boundedReport.Body;
            case BoundedTelemetryReport.WithEntriesLeftOut withEntriesLeftOut:
                Log.SizeLimitReached(
                    _logger,
                    TelemetryReportSizeLimit.Bytes,
                    withEntriesLeftOut.EvaluationsLeftOut,
                    withEntriesLeftOut.CapturedContextsLeftOut,
                    null);
                return boundedReport.Body;
            default:
                throw new InvalidOperationException("The bounded telemetry report is not one the reporter knows.");
        }
    }

    private static byte[] JsonOf(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, TelemetryWire.ReportWriterOptions))
        {
            write(json);
        }

        return buffer.ToArray();
    }

    private static void WriteArrayOfJson(Utf8JsonWriter json, string propertyName, IReadOnlyList<byte[]> elementsJson)
    {
        json.WriteStartArray(propertyName);
        foreach (var elementJson in elementsJson)
        {
            json.WriteRawValue(elementJson, skipInputValidation: true);
        }

        json.WriteEndArray();
    }

    private static void WriteAggregated(Utf8JsonWriter json, AggregatedEvent aggregated) =>
        WriteAggregated(
            json, aggregated.StartTime, aggregated.EndTime, aggregated.Count, aggregated.Event, TelemetryWire.Event);

    private static void WriteInvalidContext(Utf8JsonWriter json, InvalidContextEntry invalid) =>
        WriteAggregated(
            json, invalid.StartTime, invalid.EndTime, invalid.Count, invalid.Event, TelemetryWire.InvalidContext);

    private static void WriteAggregated<TEvent>(
        Utf8JsonWriter json,
        DateTimeOffset startTime,
        DateTimeOffset endTime,
        int count,
        TEvent aggregatedEvent,
        JsonTypeInfo<TEvent> eventType)
    {
        json.WriteStartObject();
        json.WriteString("startTime", Timestamp(startTime));
        json.WriteString("endTime", Timestamp(endTime));
        json.WriteNumber("count", count);
        json.WritePropertyName("event");
        JsonSerializer.Serialize(json, aggregatedEvent, eventType);
        json.WriteEndObject();
    }

    private static void WriteTrackedEvent(Utf8JsonWriter json, TrackedEventEntry trackedEvent)
    {
        json.WriteStartObject();
        json.WriteString("name", trackedEvent.Name);

        if (trackedEvent.Context.Kind is { } kind)
        {
            json.WriteString("contextKind", kind);
        }

        if (trackedEvent.Context.Identifier is { } identifier)
        {
            json.WriteString("contextIdentifier", identifier);
        }

        if (trackedEvent.Value?.JsonNumber is { } number)
        {
            json.WritePropertyName("value");
            json.WriteRawValue(number, skipInputValidation: true);
        }

        if (trackedEvent.DetailsJson is { } detailsJson)
        {
            json.WritePropertyName("details");
            json.WriteRawValue(detailsJson, skipInputValidation: true);
        }

        json.WriteString("happenedAt", Timestamp(trackedEvent.HappenedAt));
        json.WriteEndObject();
    }

    // Only identified, non-anonymous contexts are ever captured, so `anonymous` is left out rather
    // than sent as a constant false.
    private static void WriteContext(Utf8JsonWriter json, Context context)
    {
        json.WriteStartObject();
        json.WriteString("id", context.Id);
        json.WriteString("kind", ContextKinds.EffectiveKind(context));

        if (context.Name is not null)
        {
            json.WriteString("name", context.Name);
        }

        if (context.Traits.Count > 0)
        {
            json.WritePropertyName("traits");
            WriteTraits(json, context.Traits);
        }

        json.WriteEndObject();
    }

    private static void WriteTraits(Utf8JsonWriter json, TraitCollection traits)
    {
        json.WriteStartObject();
        foreach (var trait in traits)
        {
            json.WritePropertyName(trait.Key);
            WriteTrait(json, trait.Value);
        }

        json.WriteEndObject();
    }

    private static void WriteTrait(Utf8JsonWriter json, TraitValue trait)
    {
        var partsLeftToWrite = new Stack<TraitJsonPart>();
        StartWritingTrait(json, trait, partsLeftToWrite);
        while (partsLeftToWrite.Count > 0)
        {
            switch (partsLeftToWrite.Pop())
            {
                case TraitJsonPart.MemberName memberName:
                    json.WritePropertyName(memberName.Name);
                    break;
                case TraitJsonPart.Trait nestedTrait:
                    StartWritingTrait(json, nestedTrait.Value, partsLeftToWrite);
                    break;
                case TraitJsonPart.EndOfArray:
                    json.WriteEndArray();
                    break;
                case TraitJsonPart.EndOfObject:
                    json.WriteEndObject();
                    break;
                default:
                    throw new InvalidOperationException("The part of a trait's JSON is not one the reporter knows.");
            }
        }
    }

    private static void StartWritingTrait(Utf8JsonWriter json, TraitValue trait, Stack<TraitJsonPart> partsLeftToWrite)
    {
        switch (trait.Kind)
        {
            case TraitValueKind.String:
                json.WriteStringValue(trait.StringValue);
                break;
            case TraitValueKind.Boolean:
                json.WriteBooleanValue(trait.BooleanValue);
                break;
            case TraitValueKind.Number:
                WriteNumber(json, trait);
                break;
            case TraitValueKind.Array:
                json.WriteStartArray();
                partsLeftToWrite.Push(new TraitJsonPart.EndOfArray());
                foreach (var element in trait.Elements.Reverse())
                {
                    partsLeftToWrite.Push(new TraitJsonPart.Trait(element));
                }

                break;
            case TraitValueKind.Object:
                json.WriteStartObject();
                partsLeftToWrite.Push(new TraitJsonPart.EndOfObject());
                foreach (var member in (trait.Members ?? EmptyMembers).Reverse())
                {
                    partsLeftToWrite.Push(new TraitJsonPart.Trait(member.Value));
                    partsLeftToWrite.Push(new TraitJsonPart.MemberName(member.Key));
                }

                break;
            default:
                json.WriteNullValue();
                break;
        }
    }

    private static void WriteNumber(Utf8JsonWriter json, TraitValue trait)
    {
        if (trait.IsIntegral)
        {
            json.WriteNumberValue(trait.IntegerValue);
            return;
        }

        var number = trait.DoubleValue;
        if (double.IsNaN(number) || double.IsInfinity(number))
        {
            json.WriteNullValue();
            return;
        }

        json.WriteNumberValue(number);
    }

    // RFC 3339 with a trailing Z, the spelling the other SDKs send and the server parses.
    private static string Timestamp(DateTimeOffset moment) =>
        moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static class Log
    {
        internal static readonly Action<ILogger, Exception?> Sent =
            LoggerMessage.Define(
                LogLevel.Debug, new EventId(1, "Sent"), "Telemetry report successfully sent.");

        internal static readonly Action<ILogger, Exception?> SendFailed =
            LoggerMessage.Define(
                LogLevel.Warning,
                new EventId(2, "SendFailed"),
                "Error attempting to send telemetry data.");

        internal static readonly Action<ILogger, int, Exception?> Discarded =
            LoggerMessage.Define<int>(
                LogLevel.Warning,
                new EventId(4, "Discarded"),
                "The telemetry endpoint responded with status {Status}. The events in this report "
                    + "were discarded.");

        internal static readonly Action<ILogger, int, int, int, Exception?> SizeLimitReached =
            LoggerMessage.Define<int, int, int>(
                LogLevel.Warning,
                new EventId(5, "SizeLimitReached"),
                "The telemetry report reached the telemetry report size limit of {SizeLimitBytes} bytes. "
                    + "{EvaluationsLeftOut} evaluations and {CapturedContextsLeftOut} captured contexts were not "
                    + "reported.");
    }

    private abstract record TraitJsonPart
    {
        internal sealed record MemberName(string Name) : TraitJsonPart;

        internal sealed record Trait(TraitValue Value) : TraitJsonPart;

        internal sealed record EndOfArray : TraitJsonPart;

        internal sealed record EndOfObject : TraitJsonPart;
    }

    private sealed class EventReportWriter(
        string serverSdkKey, SdkIdentity identity, Metadata? metadata, EventReport report) : ITelemetryReportWriter
    {
        public byte[] EvaluationJsonOf(AggregatedEvent evaluation) =>
            JsonOf(json => WriteAggregated(json, evaluation));

        public byte[] CapturedContextJsonOf(Context capturedContext) =>
            JsonOf(json => WriteContext(json, capturedContext));

        public byte[] BodyHolding(
            IReadOnlyList<byte[]> evaluationsJson, IReadOnlyList<byte[]> capturedContextsJson, DroppedCounts dropped) =>
            JsonOf(json =>
            {
                json.WriteStartObject();
                json.WriteString("serverSdkKey", serverSdkKey);
                Transports.WriteMetaContext(json, identity, metadata);

                json.WriteStartObject("discreteEvents");
                WriteArrayOfJson(json, "capturedContexts", capturedContextsJson);
                json.WriteStartArray("trackedEvents");
                foreach (var trackedEvent in report.TrackedEvents)
                {
                    WriteTrackedEvent(json, trackedEvent);
                }

                json.WriteEndArray();
                json.WriteEndObject();

                json.WriteStartObject("aggregatedEvents");
                WriteArrayOfJson(json, "evaluatedConfig", evaluationsJson);
                json.WriteStartArray("invalidContext");
                foreach (var invalid in report.InvalidContexts)
                {
                    WriteInvalidContext(json, invalid);
                }

                json.WriteEndArray();
                json.WriteEndObject();

                json.WriteStartObject("droppedEvents");
                json.WriteNumber("evaluatedConfig", dropped.Evaluations);
                json.WriteNumber("capturedContexts", dropped.CapturedContexts);
                json.WriteEndObject();

                json.WriteEndObject();
            });
    }
}
