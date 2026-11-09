using System.Diagnostics;
using System.Text;
using TicketFlow.Contracts;

namespace TicketFlow.Infrastructure.Telemetry;

/// <summary>
/// Custom spans and W3C trace context propagation for the outbox and RabbitMQ.
/// The context travels HTTP request -> outbox row (traceparent column) -> AMQP headers -> consumer,
/// so one trace covers the whole asynchronous flow.
/// </summary>
public static class MessagingTelemetry
{
    public const string ActivitySourceName = "TicketFlow.Messaging";
    internal const int MaxTraceStateLength = 512;

    internal static readonly ActivitySource Source = new(ActivitySourceName);

    // BCL propagator (W3C traceparent/tracestate + baggage by default), no OpenTelemetry API dependency needed.
    private static DistributedContextPropagator Propagator => DistributedContextPropagator.Current;

    /// <summary>W3C context of the ambient activity, stored on the outbox row so the relay can continue the trace.</summary>
    internal static (string? TraceParent, string? TraceState) CaptureCurrentContext()
    {
        var activity = Activity.Current;
        if (activity is not { IdFormat: ActivityIdFormat.W3C })
        {
            return (null, null);
        }

        // Oversized tracestate is dropped rather than failing the business transaction (W3C allows dropping it).
        var traceState = activity.TraceStateString is { Length: <= MaxTraceStateLength } state ? state : null;
        return (activity.Id, traceState);
    }

    /// <summary>Producer span for relaying one outbox row; its parent is the context captured when the row was written.</summary>
    internal static Activity? StartPublish(string routingKey, Guid messageId, string? traceParent, string? traceState)
    {
        ActivityContext.TryParse(traceParent, traceState, isRemote: true, out var parent);
        var activity = Source.StartActivity($"publish {routingKey}", ActivityKind.Producer, parent);
        SetMessagingTags(activity, "publish", "send", routingKey, messageId.ToString());
        return activity;
    }

    /// <summary>Consumer span around handling one delivery, continuing the trace from the AMQP headers.</summary>
    internal static Activity? StartProcess(string queue, string routingKey, string? messageId, IDictionary<string, object?>? headers)
    {
        var activity = Source.StartActivity($"process {routingKey}", ActivityKind.Consumer, ExtractContext(headers));
        SetMessagingTags(activity, "process", "process", routingKey, messageId);
        activity?.SetTag("messaging.destination.subscription.name", queue);
        return activity;
    }

    /// <summary>AMQP headers carrying the publish span's context, or the stored one when tracing is not enabled.</summary>
    internal static Dictionary<string, object?> CreatePublishHeaders(Activity? publishActivity, string? storedTraceParent, string? storedTraceState)
    {
        var headers = new Dictionary<string, object?>();
        if (publishActivity is not null)
        {
            InjectContext(publishActivity, headers);
        }
        else if (storedTraceParent is not null)
        {
            headers["traceparent"] = storedTraceParent;
            if (storedTraceState is not null)
            {
                headers["tracestate"] = storedTraceState;
            }
        }

        return headers;
    }

    public static void InjectContext(Activity? activity, IDictionary<string, object?> headers) =>
        Propagator.Inject(activity, headers, static (carrier, key, value) =>
        {
            if (carrier is IDictionary<string, object?> dictionary)
            {
                dictionary[key] = value;
            }
        });

    public static ActivityContext ExtractContext(IDictionary<string, object?>? headers)
    {
        if (headers is null)
        {
            return default;
        }

        Propagator.ExtractTraceIdAndState(headers, GetHeader, out var traceParent, out var traceState);
        return ActivityContext.TryParse(traceParent, traceState, isRemote: true, out var context) ? context : default;
    }

    // RabbitMQ delivers string header values as byte[].
    private static void GetHeader(object? carrier, string name, out string? value, out IEnumerable<string>? values)
    {
        values = null;
        value = carrier is IDictionary<string, object?> headers && headers.TryGetValue(name, out var raw)
            ? raw switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string text => text,
                _ => null,
            }
            : null;
    }

    private static void SetMessagingTags(Activity? activity, string operationName, string operationType, string routingKey, string? messageId)
    {
        if (activity is not { IsAllDataRequested: true })
        {
            return;
        }

        activity.SetTag("messaging.system", "rabbitmq");
        activity.SetTag("messaging.operation.name", operationName);
        activity.SetTag("messaging.operation.type", operationType);
        activity.SetTag("messaging.destination.name", MessageTopology.EventsExchange);
        activity.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
        activity.SetTag("messaging.message.id", messageId);
    }
}
