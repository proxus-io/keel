using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Keel.Runtime.Diagnostics;

namespace Keel.AspNetCore.Tests;

/// <summary>The "Keel" ActivitySource / Meter: spans for the API call, SQL and the session commit; request and row metrics; trace id in
/// problems — and never a parameter value, body value or tenant id in a span or metric.</summary>
public sealed class ObservabilityTests(ApiFixture api)
{
    [Fact]
    public async Task ApiCalls_EmitSpansAndMetrics_WithoutValues()
    {
        var traceId = ActivityTraceId.CreateRandom();
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is KeelInstrumentation.Name or "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => { if (a.TraceId == traceId) spans.Enqueue(a); },
        };
        ActivitySource.AddActivityListener(listener);
        var measurements = new ConcurrentQueue<(string Name, double Value, Dictionary<string, object?> Tags)>();
        using var meters = new MeterListener
        {
            InstrumentPublished = (instrument, l) => { if (instrument.Meter.Name == KeelInstrumentation.Name) l.EnableMeasurementEvents(instrument); },
        };
        meters.SetMeasurementEventCallback<double>((i, v, tags, _) => measurements.Enqueue((i.Name, v, Tags(tags))));
        meters.SetMeasurementEventCallback<long>((i, v, tags, _) => measurements.Enqueue((i.Name, v, Tags(tags))));
        meters.Start();

        var t = new Tenant(api);
        var secret = "Secret-" + Guid.NewGuid().ToString("N");
        var created = await Send(t.Manager, HttpMethod.Post, $"/api/data/{Product.EntityId}", traceId,
            $$"""{"name":"{{secret}}","sku":"{{secret}}","price":10,"cost":4,"ownerId":"{{t.ManagerId}}"}""");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var query = await Send(t.Manager, HttpMethod.Post, $"/api/data/{Product.EntityId}/query", traceId,
            $$$"""{"filter":{"field":"Name","op":"eq","value":"{{{secret}}}"}}""");
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var missing = await Send(t.Manager, HttpMethod.Get, $"/api/data/{Product.EntityId}/{Guid.CreateVersion7()}", traceId, null);
        using (var problem = JsonDocument.Parse(await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
            Assert.Equal(traceId.ToHexString(), problem.RootElement.GetProperty("traceId").GetString());

        var all = spans.ToList();
        var keelQuery = Assert.Single(all, a => a.OperationName == "keel query");
        Assert.Equal(Product.EntityId, keelQuery.GetTagItem(KeelInstrumentation.EntityTag));
        Assert.Equal("query", keelQuery.GetTagItem(KeelInstrumentation.OperationTag));
        Assert.Equal(200, keelQuery.GetTagItem(KeelInstrumentation.StatusCodeTag));
        var select = Assert.Single(all, a => a.Parent == keelQuery || a.ParentSpanId == keelQuery.SpanId);
        Assert.Equal(("SELECT", "postgresql", ActivityKind.Client), (select.OperationName, select.GetTagItem(KeelInstrumentation.DbSystemTag), select.Kind));
        Assert.Equal(1, select.GetTagItem(KeelInstrumentation.ReturnedRowsTag));

        var create = Assert.Single(all, a => a.OperationName == "keel create");
        var commit = Assert.Single(all, a => a.OperationName == "keel session.commit" && a.ParentSpanId == create.SpanId);
        Assert.Contains(all, a => a.OperationName == "INSERT" && a.TraceId == traceId);
        Assert.Equal(1, commit.GetTagItem("keel.session.affected"));

        var get = Assert.Single(all, a => a.OperationName == "keel get");
        Assert.Equal(ActivityStatusCode.Error, get.Status);
        Assert.Equal("keel_404", get.GetTagItem(KeelInstrumentation.ErrorTypeTag));

        // No value from a body, a filter or the caller ends up in telemetry.
        foreach (var span in all)
        {
            foreach (var (key, value) in span.TagObjects)
            {
                var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                Assert.DoesNotContain(secret, text);
                Assert.DoesNotContain(t.Id.ToString(), text);
                Assert.DoesNotContain(t.ManagerId.ToString(), text);
            }
        }

        var metrics = measurements.ToList();
        Assert.Contains(metrics, m => m.Name == "keel.request.duration" && Equals(m.Tags.GetValueOrDefault(KeelInstrumentation.OperationTag), "query")
            && Equals(m.Tags.GetValueOrDefault(KeelInstrumentation.EntityTag), Product.EntityId) && Equals(m.Tags.GetValueOrDefault(KeelInstrumentation.StatusCodeTag), 200));
        Assert.Contains(metrics, m => m.Name == "keel.query.rows" && Equals(m.Tags.GetValueOrDefault(KeelInstrumentation.EntityTag), Product.EntityId));
        Assert.Contains(metrics, m => m.Name == "keel.db.duration" && Equals(m.Tags.GetValueOrDefault(KeelInstrumentation.DbSystemTag), "postgresql"));
        Assert.Contains(metrics, m => m.Name == "keel.session.commit.duration");
        Assert.All(metrics, m => Assert.All(m.Tags.Values, v => Assert.DoesNotContain(secret, Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "")));
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, ActivityTraceId traceId, string? json)
    {
        var request = new HttpRequestMessage(method, url);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Add("traceparent", $"00-{traceId.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01");
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static Dictionary<string, object?> Tags(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in tags) result[k] = v;
        return result;
    }
}
