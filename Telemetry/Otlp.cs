using Google.Protobuf;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Metrics.V1;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pulse;

static class Otlp
{
    static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));
    internal record Decoded(List<Sample> Rows,Dictionary<int,int>? HistogramLengths);

    public static byte[] Reply(int rejected,bool protobuf)
    {
        // Empty Export*ServiceResponse has the same encoding for all three signals.
        if (rejected==0) return protobuf ? [] : "{}"u8.ToArray();
        var response=new ExportMetricsServiceResponse {
            PartialSuccess=new ExportMetricsPartialSuccess {
                RejectedDataPoints=rejected,
                ErrorMessage="Hourly metric series limit reached. Reduce distinct label values or metric names."
            }
        };
        return protobuf ? response.ToByteArray() :
            System.Text.Encoding.UTF8.GetBytes(JsonFormatter.Default.Format(response));
    }

    public static Decoded Decode(string project,string kind,byte[] packet,bool protobuf)
    {
        List<Sample> rows=[];
        Dictionary<int,int>? histogramLengths=null;
        long received=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        void Add(Sample sample)
        {
            if(rows.Count>=Pipeline.MaxBatch) throw new InvalidDataException("Too many records");
            rows.Add(sample);
        }
        static string Id(ByteString bytes,int n)
        {
            if(bytes.Length==0) return "";
            if(bytes.Length!=n) throw new InvalidDataException("Invalid OTLP identifier");
            return Convert.ToHexStringLower(bytes.Span);
        }
        static long Millis(ulong ns)=>(long)(ns/1_000_000);
        try
        {
            string json=protobuf ? "" : NormalizeJson(packet);
            switch(kind)
            {
                case "log":
                    var logs=protobuf ? ExportLogsServiceRequest.Parser.ParseFrom(packet)
                        : Parser.Parse<ExportLogsServiceRequest>(json);
                    foreach(var r in logs.ResourceLogs)
                    {
                        var resource=Tags(r.Resource?.Attributes);
                        string service=ExtractService(resource);
                        foreach(var scope in r.ScopeLogs)
                        foreach(var log in scope.LogRecords)
                        {
                            long ts=Millis(log.TimeUnixNano!=0 ? log.TimeUnixNano : log.ObservedTimeUnixNano);
                            var tags=Tags(log.Attributes,resource);
                            string message;
                            if(log.Body?.KvlistValue is { } values)
                            {
                                tags=Tags(values.Values,tags);
                                message=tags.GetValueOrDefault("message","structured log");
                            }
                            else message=Value(log.Body);
                            Add(new(project,ts==0 ? received : ts,"log",service,log.EventName=="" ? "log" : log.EventName,
                                0,Severity((int)log.SeverityNumber,log.SeverityText),message,
                                Id(log.TraceId,16),Id(log.SpanId,8),Tags:tags));
                        }
                    }
                    break;
                case "span":
                    var traces=protobuf ? ExportTraceServiceRequest.Parser.ParseFrom(packet)
                        : Parser.Parse<ExportTraceServiceRequest>(json);
                    foreach(var r in traces.ResourceSpans)
                    {
                        var resource=Tags(r.Resource?.Attributes);
                        string service=ExtractService(resource);
                        foreach(var scope in r.ScopeSpans)
                        foreach(var span in scope.Spans)
                        {
                            if(span.TraceId.IsEmpty || span.SpanId.IsEmpty || span.EndTimeUnixNano<span.StartTimeUnixNano)
                                throw new InvalidDataException("Invalid span context or window");
                            var tags=Tags(span.Attributes,resource);
                            tags["span.kind"]=span.Kind.ToString();
                            Add(new(project,Millis(span.StartTimeUnixNano),"span",service,span.Name,
                                (span.EndTimeUnixNano-span.StartTimeUnixNano)/1_000_000d,
                                (int?)span.Status?.Code==2 ? "ERROR" : "INFO",span.Status?.Message??"",
                                Id(span.TraceId,16),Id(span.SpanId,8),Id(span.ParentSpanId,8),tags));
                        }
                    }
                    break;
                case "metric":
                    var metrics=protobuf ? ExportMetricsServiceRequest.Parser.ParseFrom(packet)
                        : Parser.Parse<ExportMetricsServiceRequest>(json);
                    foreach(var r in metrics.ResourceMetrics)
                    {
                        var resource=Tags(r.Resource?.Attributes);
                        string service=ExtractService(resource);
                        foreach(var scope in r.ScopeMetrics)
                        foreach(var metric in scope.Metrics)
                        {
                            void Point(ulong ns,double number,IEnumerable<KeyValue> attributes,
                                Exemplar? exemplar,string suffix="")
                            {
                                var tags=Tags(attributes,resource);
                                if(metric.Unit!="") tags["unit"]=metric.Unit;
                                tags["instrument"]=metric.DataCase.ToString();
                                Add(new(project,ns==0 ? received : Millis(ns),"metric",service,metric.Name+suffix,number,
                                    TraceId:exemplar==null ? "" : Id(exemplar.TraceId,16),
                                    SpanId:exemplar==null ? "" : Id(exemplar.SpanId,8), Tags:tags));
                            }
                            if (metric.Histogram is { } histogram)
                            {
                                foreach(var p in histogram.DataPoints)
                                {
                                    int start=rows.Count;
                                    var ex=p.Exemplars.FirstOrDefault();
                                    Point(p.TimeUnixNano,p.Count,p.Attributes,ex,".count");
                                    if(p.HasSum) Point(p.TimeUnixNano,p.Sum,p.Attributes,ex,".sum");
                                    if(p.HasMin) Point(p.TimeUnixNano,p.Min,p.Attributes,ex,".min");
                                    if(p.HasMax) Point(p.TimeUnixNano,p.Max,p.Attributes,ex,".max");
                                    if(p.BucketCounts.Count!=0 && p.BucketCounts.Count!=p.ExplicitBounds.Count+1)
                                        throw new InvalidDataException("Inconsistent histogram bounds");
                                    ulong cumulative=0;
                                    for(int i=0;i<p.BucketCounts.Count;i++)
                                    {
                                        cumulative=checked(cumulative+p.BucketCounts[i]);
                                        string le=i<p.ExplicitBounds.Count
                                            ? p.ExplicitBounds[i].ToString("R",CultureInfo.InvariantCulture) : "+Inf";
                                        var bound=new KeyValue{Key="le",Value=new AnyValue{StringValue=le}};
                                        Point(p.TimeUnixNano,cumulative,p.Attributes.Prepend(bound),ex,".bucket");
                                    }
                                    // Admission is all-or-nothing per input data point. Retain row
                                    // boundaries only, never a reference to the unredacted export.
                                    (histogramLengths??=new())[start]=rows.Count-start;
                                }
                                continue;
                            }
                            var points=metric.Gauge?.DataPoints??metric.Sum?.DataPoints;
                            if(points==null) throw new InvalidDataException("Supported instruments: gauge, sum, histogram");
                            foreach(var p in points)
                            {
                                double number=p.ValueCase switch {
                                    NumberDataPoint.ValueOneofCase.AsDouble=>p.AsDouble,
                                    NumberDataPoint.ValueOneofCase.AsInt=>p.AsInt,
                                    _=>throw new InvalidDataException("Missing metric value")
                                };
                                Point(p.TimeUnixNano,number,p.Attributes,p.Exemplars.FirstOrDefault());
                            }
                        }
                    }
                    break;
                default: throw new InvalidDataException("Unknown signal");
            }
        }
        catch(Exception e) when(e is InvalidProtocolBufferException or InvalidJsonException or JsonException
            or FormatException or OverflowException or ArgumentException or InvalidOperationException)
        {
            // Do not reflect protobuf/JSON errors containing user input.
            throw new InvalidDataException("Invalid OTLP export");
        }
        return new(rows,histogramLengths);
    }

    static string ExtractService(Dictionary<string,string> tags)
        => tags.Remove("service.name",out var name) ? name : "unknown";
    static Dictionary<string,string> Tags(IEnumerable<KeyValue>? values,Dictionary<string,string>? basis=null)
    {
        var tags=basis==null ? new Dictionary<string,string>() : new Dictionary<string,string>(basis);
        if(values!=null)
            foreach(var kv in values)
            {
                if(tags.Count>=32 && kv.Key!="service.name") continue;
                tags[kv.Key]=Value(kv.Value);
            }
        return tags;
    }

    static string Value(AnyValue? value)=>value?.ValueCase switch
    {
        AnyValue.ValueOneofCase.StringValue => value.StringValue,
        AnyValue.ValueOneofCase.BoolValue => value.BoolValue ? "true":"false",
        AnyValue.ValueOneofCase.IntValue => value.IntValue.ToString(CultureInfo.InvariantCulture),
        AnyValue.ValueOneofCase.DoubleValue => value.DoubleValue.ToString(CultureInfo.InvariantCulture),
        AnyValue.ValueOneofCase.None or null => "",
        // Never forward raw binary data, nested maps or arrays of potential credentials.
        _ => "[REDACTED]"
    };

    static string Severity(int n,string text)=> n switch {
        >=17=>"ERROR",>=13=>"WARN",>=9=>"INFO",>0=>"DEBUG",
        _=>text.ToUpperInvariant() switch {
            "FATAL" or "ERROR" or "CRITICAL"=>"ERROR","WARNING" or "WARN"=>"WARN",
            "TRACE" or "DEBUG"=>"DEBUG",_=>"INFO"
        }
    };

    // OTLP JSON encodes trace/span IDs in hex, whereas ProtoJSON expects base64 bytes.
    static string NormalizeJson(byte[] packet)
    {
        static void Normalize(JsonNode? node)
        {
            if(node is JsonObject obj)
            {
                foreach(var pair in obj.ToArray())
                {
                    if(pair.Key is "traceId" or "spanId" or "parentSpanId")
                    {
                        string hex=pair.Value?.GetValue<string>()??"";
                        if(hex.Length>32) throw new InvalidDataException("Invalid OTLP ID");
                        obj[pair.Key]=Convert.ToBase64String(Convert.FromHexString(hex));
                    }
                    else Normalize(pair.Value);
                }
            }
            else if(node is JsonArray array)
                foreach(var child in array) Normalize(child);
        }
        var root=JsonNode.Parse(packet) as JsonObject ?? throw new InvalidDataException("Expected OTLP object");
        Normalize(root);
        return root.ToJsonString();
    }
}
