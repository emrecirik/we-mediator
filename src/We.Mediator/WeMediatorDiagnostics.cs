using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace We.Mediator;

/// <summary>
/// Names of the OpenTelemetry-compatible sources We.Mediator emits on. Nothing is recorded unless a listener subscribes,
/// for example <c>tracing.AddSource(WeMediatorDiagnostics.ActivitySourceName)</c> and <c>metrics.AddMeter(WeMediatorDiagnostics.MeterName)</c>.
/// </summary>
public static class WeMediatorDiagnostics
{
    /// <summary>
    /// The <see cref="ActivitySource"/> name. Every <c>Send</c> and <c>Publish</c> starts an activity named
    /// <c>"Send {RequestType}"</c> or <c>"Publish {NotificationType}"</c>, tagged with <see cref="RequestTypeTag"/>.
    /// </summary>
    public const string ActivitySourceName = "We.Mediator";

    /// <summary>
    /// The <see cref="Meter"/> name. It has one histogram, <see cref="DurationInstrumentName"/>, in seconds, tagged with
    /// <see cref="OperationTag"/>, <see cref="RequestTypeTag"/> and, on failure, <see cref="ErrorTypeTag"/>.
    /// </summary>
    public const string MeterName = "We.Mediator";

    /// <summary>The histogram that records how long each <c>Send</c> and <c>Publish</c> took, in seconds.</summary>
    public const string DurationInstrumentName = "we_mediator.request.duration";

    /// <summary>Tag holding <c>send</c> or <c>publish</c>.</summary>
    public const string OperationTag = "we_mediator.operation";

    /// <summary>Tag holding the full name of the request or notification type.</summary>
    public const string RequestTypeTag = "we_mediator.request.type";

    /// <summary>Tag holding the full name of the exception type when the call failed.</summary>
    public const string ErrorTypeTag = "error.type";
}

internal sealed class Telemetry : IDisposable
{
    private static readonly string? Version = typeof(Telemetry).Assembly.GetName().Version?.ToString();
    private static readonly ActivitySource Source = new(WeMediatorDiagnostics.ActivitySourceName, Version);
    private static readonly Histogram<double> Duration = new Meter(WeMediatorDiagnostics.MeterName, Version)
        .CreateHistogram<double>(WeMediatorDiagnostics.DurationInstrumentName, "s", "Duration of We.Mediator Send and Publish calls.");

    private readonly string _operation;
    private readonly string? _type;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Activity? _activity;
    private string? _error;

    public Telemetry(string operation, Type type)
    {
        _operation = operation;
        _type = type.FullName;
        _activity = Source.StartActivity((operation == "send" ? "Send " : "Publish ") + type.Name);
        _activity?.SetTag(WeMediatorDiagnostics.RequestTypeTag, _type);
    }

    public static bool Enabled => Source.HasListeners() || Duration.Enabled;

    public void Fail(Exception exception)
    {
        _error = exception.GetType().FullName;
        _activity?.SetTag(WeMediatorDiagnostics.ErrorTypeTag, _error);
        _activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
    }

    public void Dispose()
    {
        _activity?.Dispose();
        var tags = new TagList
        {
            { WeMediatorDiagnostics.OperationTag, _operation },
            { WeMediatorDiagnostics.RequestTypeTag, _type },
        };
        if (_error is not null)
        {
            tags.Add(WeMediatorDiagnostics.ErrorTypeTag, _error);
        }

        Duration.Record(Stopwatch.GetElapsedTime(_started).TotalSeconds, tags);
    }
}
