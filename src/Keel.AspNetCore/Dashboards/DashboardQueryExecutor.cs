using System.Collections.Concurrent;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Dashboards.Query;

namespace Keel.AspNetCore.Dashboards;

/// <summary>
/// Executes the widget queries of one request (<see cref="DashboardQueryEndpoints"/>): builds the regular API call per source
/// (<see cref="DashboardInnerCalls"/>), runs it as the viewer (<see cref="DashboardQueryInvoker"/>; identical calls of the batch once) and
/// shapes the answer into a frame (<see cref="DashboardFrames"/>). Never throws for one query: every failure becomes that query's status.
/// </summary>
internal sealed class DashboardQueryExecutor(KeelCall call, DashboardQueryScope scope, CancellationToken ct)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<InnerResponse>>> _calls = new(StringComparer.Ordinal);
    private readonly DashboardFrames _frames = new(call.Runtime.Registry, call.Text);
    private ModelRegistry Registry => call.Runtime.Registry;

    /// <summary>A failed API call (its response decides the query's status).</summary>
    private sealed class InnerFailure(InnerResponse response) : Exception
    {
        public InnerResponse Response { get; } = response;
    }

    public async Task<DashboardQueryResult> RunAsync(int index)
    {
        var item = scope.Request.Queries[index];
        if (scope.ParseErrors[index] is { } error) return DashboardQueryResult.Fail(item.Widget, item.Ref, "invalid", error);
        var q = scope.Queries[index]!;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(DashboardQueryEndpoints.QueryTimeout);
        try
        {
            var frame = await FrameAsync(item, q, scope.Ranges[index], deadline.Token);
            if (frame is null) return DashboardQueryResult.Deny(item.Widget, q.Ref);
            if (q.LiveMode is not null) frame.Live = item.Widget + "." + q.Ref;
            return DashboardQueryResult.Success(item.Widget, q.Ref, frame);
        }
        catch (InnerFailure f)
        {
            return DashboardQueryInvoker.Failure(item.Widget, q.Ref, f.Response);
        }
        catch (KeelQueryException ex)
        {
            return DashboardQueryResult.Fail(item.Widget, q.Ref, ex.Code ?? "invalid", ex.Message);
        }
        catch (OperationCanceledException) when (!call.Aborted.IsCancellationRequested)
        {
            return DashboardQueryResult.Fail(item.Widget, q.Ref, "timeout", "The query took too long.");
        }
        catch (JsonException)
        {
            return DashboardQueryResult.Fail(item.Widget, q.Ref, "internal", "An unexpected error occurred.");
        }
    }

    /// <summary>The frame of one query; null = forbidden (unknown entity: the same answer as a denied one).</summary>
    private async Task<DataFrame?> FrameAsync(DashboardQueryItem item, WidgetQuery q, DashboardRange range, CancellationToken token)
    {
        var zone = ZoneArgs.Of(item.Time?.Zone ?? scope.Request.Time.Zone);
        EntityDescriptor? entity = null;
        if (q.Entity is { } entityId && (entity = Registry.Find(entityId)) is null) return null;
        switch (q.Source)
        {
            case WidgetQuerySource.Entity:
            {
                var grouped = q.GroupBy is not null || q.Aggregates.Count > 0;
                if (q.Compare && q.TimeField is null && entity!.Kind != EntityKind.Telemetry)
                    throw new KeelQueryException("'compare' needs 'timeField'.");
                using var main = await CallAsync(DashboardInnerCalls.Entity(q, entity!, Registry, range, zone, scope.Values), token);
                var frame = grouped ? _frames.Groups(main.RootElement, q, entity!) : _frames.Rows(main.RootElement, q, entity!);
                if (q.Compare)
                {
                    var totals = grouped ? q : q with { Aggregates = [new WidgetAggregate(null, "count")] };
                    using var previous = await CallAsync(
                        DashboardInnerCalls.Entity(totals, entity!, Registry, range.Previous, zone, scope.Values, totalsOnly: true), token);
                    frame.Previous = DashboardFrames.Previous(previous.RootElement);
                }
                return frame;
            }
            case WidgetQuerySource.Telemetry:
            {
                if (range.IsEmpty) return EmptySeries();
                using var doc = await CallAsync(DashboardInnerCalls.Telemetry(q, entity!, Registry, range, zone, item.Width, scope.Values), token);
                return _frames.Series(doc.RootElement, q, entity!, objectSeries: false);
            }
            case WidgetQuerySource.ObjectSeries:
            {
                var ids = Ids(q, entity!.Id);
                if (range.IsEmpty || ids.Count == 0) return EmptySeries();
                using var doc = await CallAsync(DashboardInnerCalls.ObjectSeries(q, entity, ids[0], range, zone, item.Width), token);
                return _frames.Series(doc.RootElement, q, entity, objectSeries: true);
            }
            case WidgetQuerySource.Latest:
            {
                var ids = Ids(q, entity!.Id);
                using var doc = await CallAsync(DashboardInnerCalls.Latest(q, entity, ids), token);
                return _frames.Latest(doc.RootElement, q, entity, ids);
            }
            default:
            {
                IReadOnlyList<Guid>? ids = q.Ids is null ? null : Ids(q, q.Entity);
                var take = q.Take ?? DashboardQueryLimits.DefaultAlarms;
                if (ids is { Count: 0 }) return DashboardFrames.Alarms(EmptyAlarms.RootElement, null, take);
                using var doc = await CallAsync(DashboardInnerCalls.Alarms(q, ids), token);
                return DashboardFrames.Alarms(doc.RootElement, ids, take);
            }
        }
    }

    private static readonly JsonDocument EmptyAlarms = JsonDocument.Parse("""{"items":[],"next":null}""");

    private DataFrame EmptySeries()
    {
        var frame = new DataFrame();
        frame.Add(new FrameField(DashboardFrames.TimeField, FrameFieldType.Time) { Caption = call.Text.Find("ui:dashboards.time") ?? "Time" });
        return frame;
    }

    /// <summary>The ids of a query: literal, or a variable's values reduced to readable objects of <paramref name="entity"/>.</summary>
    private List<Guid> Ids(WidgetQuery q, string? entity)
    {
        if (q.Ids is not { } ids) return [];
        if (ids.Param is null) return [.. ids.Ids];
        var values = scope.Values(ids.Param, entity) ?? [];
        return [.. values.Select(v => Guid.TryParse(v, out var g) ? g : (Guid?)null).OfType<Guid>().Distinct()];
    }

    /// <summary>Runs (or joins the identical running) API call; a non-success answer throws <see cref="InnerFailure"/>.</summary>
    private async Task<JsonDocument> CallAsync(InnerCall inner, CancellationToken token)
    {
        var task = _calls.GetOrAdd(inner.Key, _ => new Lazy<Task<InnerResponse>>(() =>
            DashboardQueryInvoker.InvokeAsync(call.Http, inner, DashboardQueryEndpoints.QueryTimeout, ct))).Value;
        var response = await task.WaitAsync(token);
        if (!response.IsSuccess) throw new InnerFailure(response);
        return JsonDocument.Parse(response.Body, new JsonDocumentOptions { MaxDepth = 64 });
    }
}
