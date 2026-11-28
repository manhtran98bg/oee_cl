using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rostek.Gateway.Application.MesSync;
using Rostek.Gateway.Application.Oee;
using Rostek.Gateway.Domain.Entities;
using Rostek.Gateway.UnitTests.Support;
using Xunit;

namespace Rostek.Gateway.UnitTests;

public sealed class ProductionSessionRotationTests
{
    [Fact]
    public async Task Rotation_starts_quantity_and_time_at_zero_in_realtime_and_metrics_without_resetting_raw()
    {
        var fixture = await CreateAsync();
        var oldProducts = fixture.Repository.Contexts.Single().ProductsJson;
        await fixture.Commands.RotateActiveSessionsAsync("GW", "M16-01", 200, default);
        var current = Assert.Single(fixture.Repository.Contexts);
        var product = Product(current);
        AssertFreshState(product);
        Assert.Equal(1500, product.OeeBaselineShotOkTotal);
        Assert.Equal(0, product.OeeBaselineShotNgTotal);
        Assert.Equal(1000, product.OeeBaselineRunTimeTotalSec);
        Assert.Equal(200, product.OeeBaselineStopTimeTotalSec);
        Assert.Equal(50, product.OeeBaselineErrorTimeTotalSec);
        Assert.Equal(200, product.OeeBaselineCapturedAt);
        Assert.Equal(200, product.OeeSegmentStartedAt);
        Assert.Equal(1500, current.BaselineShotOkTotal);
        Assert.Equal(oldProducts, fixture.Repository.Periods.Single(period => period.PeriodId == "OLD").ProductsJson);

        var boundary = Assert.Single(fixture.Repository.RawIntervals);
        var zero = await fixture.Realtime.BuildAsync("GW", [boundary], 200, default);
        Assert.Equal(0, Assert.Single(zero.Payload.Items).ActualQty);
        Assert.Equal(fixture.Quantities.GetCompletedQty("M16-01", "ORDER"), Assert.Single(zero.Payload.Items).TotalQty);
        var zeroMetrics = await fixture.Metrics.BuildAsync("GW", [boundary], 200, default);
        var zeroSession = Assert.Single(zeroMetrics.Metrics, metric => metric.BucketType == "session");
        Assert.Equal(0, zeroSession.ActualQty);
        Assert.Equal(0, zeroSession.RunTime);
        Assert.Equal(0, zeroSession.StopTime);
        Assert.Equal(0, zeroSession.ErrorTime);
        Assert.Equal(0, zeroSession.ProductionTime);

        var next = Raw(220, 1501, run: 1010, stop: 202, error: 51);
        fixture.Repository.RawIntervals.Add(next);
        var realtime = Assert.Single((await fixture.Realtime.BuildAsync("GW", [next], 220, default)).Payload.Items);
        var session = Assert.Single((await fixture.Metrics.BuildAsync("GW", [next], 220, default)).Metrics,
            metric => metric.BucketType == "session");
        Assert.Equal(8, realtime.ActualQty);
        Assert.Equal(8, session.ActualQty);
        Assert.Equal(fixture.Quantities.GetCompletedQty("M16-01", "ORDER") + 8, realtime.TotalQty);
        Assert.Equal(10, session.RunTime);
        Assert.Equal(2, session.StopTime);
        Assert.Equal(1, session.ErrorTime);
        Assert.Equal(20, session.ProductionTime);
        var final = await fixture.Metrics.BuildFinalSessionAsync("GW", current, 220, default);
        Assert.NotNull(final);
        Assert.Equal(session.ActualQty, final.ActualQty);
        Assert.Equal(1500, boundary.ShotOkTotal);
        Assert.Equal(1501, next.ShotOkTotal);
    }

    [Fact]
    public async Task Rotation_without_raw_clears_old_baselines_and_seeds_first_sample_at_zero()
    {
        var fixture = await CreateAsync(includeRaw: false);
        await fixture.Commands.RotateActiveSessionsAsync("GW", "M16-01", 200, default);
        var current = Assert.Single(fixture.Repository.Contexts);
        Assert.Equal(0, current.BaselineCapturedAt);
        var product = Product(current);
        AssertFreshState(product);
        Assert.Null(product.OeeBaselineShotOkTotal);
        Assert.Null(product.OeeBaselineShotNgTotal);
        Assert.Null(product.OeeBaselineRunTimeTotalSec);
        Assert.Null(product.OeeBaselineStopTimeTotalSec);
        Assert.Null(product.OeeBaselineErrorTimeTotalSec);
        Assert.Null(product.OeeBaselineCapturedAt);

        var first = Raw(210, 1500);
        fixture.Repository.RawIntervals.Add(first);
        Assert.Equal(0, Assert.Single((await fixture.Realtime.BuildAsync("GW", [first], 210, default)).Payload.Items).ActualQty);
        current = Assert.Single(fixture.Repository.Contexts);
        Assert.Equal(1500, current.BaselineShotOkTotal);
        Assert.Equal(1500, Product(current).OeeBaselineShotOkTotal);
        var next = Raw(220, 1501);
        fixture.Repository.RawIntervals.Add(next);
        Assert.Equal(8, Assert.Single((await fixture.Realtime.BuildAsync("GW", [next], 220, default)).Payload.Items).ActualQty);
        Assert.Equal(8, Assert.Single((await fixture.Metrics.BuildAsync("GW", [next], 220, default)).Metrics,
            metric => metric.BucketType == "session").ActualQty);
    }

    [Fact]
    public async Task Rotation_resets_all_products_and_preserves_metadata_and_oi_source()
    {
        var fixture = await CreateAsync();
        var previous = fixture.Repository.Contexts.Single();
        var products = JsonNode.Parse(previous.ProductsJson)!.AsArray();
        var second = products[0]!.DeepClone();
        second["product_id"] = "SECOND";
        second["quantity_update_source"] = "oi";
        second["extra"] = JsonNode.Parse("{\"batch\":\"B\"}");
        second["future_metadata"] = JsonNode.Parse("{\"version\":2}");
        products.Add(second);
        previous.ProductsJson = products.ToJsonString();
        fixture.Contexts.Upsert(previous);
        await fixture.Commands.RotateActiveSessionsAsync("GW", "M16-01", 200, default);

        var current = fixture.Repository.Contexts.Single();
        var all = JsonSerializer.Deserialize<List<OeeProductDefinition>>(current.ProductsJson)!;
        Assert.Equal(2, all.Count);
        Assert.All(all, AssertFreshState);
        Assert.Equal("oi", all[1].QuantityUpdateSource);
        Assert.Null(all[1].OeeBaselineCapturedAt);
        Assert.Null(all[1].OeeBaselineShotOkTotal);
        Assert.Null(all[1].OeeSegmentStartedAt);
        var json = JsonNode.Parse(current.ProductsJson)!;
        Assert.True(JsonNode.DeepEquals(second["extra"], json[1]!["extra"]));
        Assert.True(JsonNode.DeepEquals(second["future_metadata"], json[1]!["future_metadata"]));
        Assert.Equal(8, all[1].Gain);
        Assert.Equal(100, all[1].Target);
    }

    [Fact]
    public async Task Oi_session_rotation_does_not_emit_oee_and_resuming_oee_uses_fresh_baseline()
    {
        var fixture = await CreateAsync(source: "oi");
        await fixture.Commands.RotateActiveSessionsAsync("GW", "M16-01", 200, default);
        var current = fixture.Repository.Contexts.Single();
        AssertFreshState(Product(current));
        Assert.Null(Product(current).OeeBaselineShotOkTotal);
        var raw = Raw(210, 1600);
        fixture.Repository.RawIntervals.Add(raw);
        Assert.Empty((await fixture.Metrics.BuildAsync("GW", [raw], 210, default)).Metrics);
        Assert.Equal(0, Assert.Single((await fixture.Realtime.BuildAsync("GW", [raw], 210, default)).Payload.Items).ActualQty);
        await fixture.ChangeSourceAsync("oee", "RESUME");
        Assert.Equal(1600, Product(fixture.Repository.Contexts.Single()).OeeBaselineShotOkTotal);
        var next = Raw(220, 1601);
        fixture.Repository.RawIntervals.Add(next);
        Assert.Equal(8, Assert.Single((await fixture.Realtime.BuildAsync("GW", [next], 220, default)).Payload.Items).ActualQty);
    }

    [Fact]
    public async Task Source_changes_inside_new_session_keep_only_its_completed_oee_segments()
    {
        var fixture = await CreateAsync();
        await fixture.Commands.RotateActiveSessionsAsync("GW", "M16-01", 200, default);
        fixture.Repository.RawIntervals.Add(Raw(210, 1501));
        await fixture.ChangeSourceAsync("oi", "PAUSE");
        Assert.Equal(1, Product(fixture.Repository.Contexts.Single()).OeeAccumulatedShotOk);
        fixture.Repository.RawIntervals.Add(Raw(220, 1600));
        await fixture.ChangeSourceAsync("oee", "RESUME");
        var next = Raw(230, 1601);
        fixture.Repository.RawIntervals.Add(next);
        var realtime = Assert.Single((await fixture.Realtime.BuildAsync("GW", [next], 230, default)).Payload.Items);
        var metric = Assert.Single((await fixture.Metrics.BuildAsync("GW", [next], 230, default)).Metrics,
            item => item.BucketType == "session");
        Assert.Equal(16, realtime.ActualQty);
        Assert.Equal(16, metric.ActualQty);
    }

    private static void AssertFreshState(OeeProductDefinition product)
    {
        Assert.Equal(0, product.OeeAccumulatedShotOk);
        Assert.Equal(0, product.OeeAccumulatedShotNg);
        Assert.Equal(0, product.OeeAccumulatedRunTimeSec);
        Assert.Equal(0, product.OeeAccumulatedStopTimeSec);
        Assert.Equal(0, product.OeeAccumulatedErrorTimeSec);
        Assert.Equal(0, product.OeeAccumulatedProductionTimeSec);
        Assert.Null(product.OeeResumedAt);
    }

    private static OeeProductDefinition Product(ProductionContext context) =>
        Assert.Single(JsonSerializer.Deserialize<List<OeeProductDefinition>>(context.ProductsJson)!);

    private static PlcRawInterval Raw(long at, long ok, long run = 1000, long stop = 200, long error = 50) =>
        new()
        {
            Machine = "M16-01", ReadAt = at, ShotOkTotal = ok, RunTimeTotalSec = run,
            StopTimeTotalSec = stop, ErrorTimeTotalSec = error, RunState = "run", CycleTimeMs = 10000
        };

    private static async Task<Fixture> CreateAsync(bool includeRaw = true, string source = "oee")
    {
        var fixture = new Fixture();
        var context = new ProductionContext
        {
            SessionId = "OLD", Machine = "M16-01", OrderId = "ORDER", ServerOrderId = "ORDER",
            Status = "active", ActivePeriodStartAt = 100, CurrentPlcPeriodIndex = 1,
            BaselineCapturedAt = 100, BaselineShotOkTotal = 1000,
            ProductsJson = $$"""
                [{"product_id":"PRODUCT","gain":8,"cycle_time":10,"target":100,"quantity_update_source":"{{source}}",
                  "oee_baseline_shot_ok_total":1000,"oee_baseline_shot_ng_total":0,"oee_baseline_captured_at":100,
                  "oee_baseline_run_time_total_sec":100,"oee_baseline_stop_time_total_sec":20,"oee_baseline_error_time_total_sec":5,
                  "oee_accumulated_shot_ok":7,"oee_accumulated_shot_ng":2,"oee_accumulated_run_time_sec":30,
                  "oee_accumulated_stop_time_sec":4,"oee_accumulated_error_time_sec":3,"oee_accumulated_production_time_sec":40,
                  "oee_segment_started_at":100,"oee_resumed_at":120}]
                """
        };
        await fixture.Repository.SaveProductionContextAsync(context, default);
        await fixture.Repository.EnsureProductionPeriodAsync(context, 100, default);
        fixture.Contexts.Upsert(context);
        if (includeRaw) fixture.Repository.RawIntervals.Add(Raw(200, 1500));
        return fixture;
    }

    private sealed class Fixture
    {
        public InMemoryOeeLocalRepository Repository { get; } = new();
        public ProductionContextCache Contexts { get; } = new();
        public OrderQuantityCache Quantities { get; } = new();
        public ProductionMetricBuilder Metrics { get; }
        public RealtimeSnapshotBuilder Realtime { get; }
        public ProductionCommandService Commands { get; }
        private readonly ProductionQuantitySourceService _sources;

        public Fixture()
        {
            var config = new InMemoryConfigRepository("M16-01");
            var options = Options.Create(new MesSyncOptions());
            Metrics = new(Repository, Contexts, options, NullLogger<ProductionMetricBuilder>.Instance);
            Realtime = new(Repository, Contexts, Quantities, new TestRuntimeConfigurationProvider(("M16-01", true)));
            Commands = new(Repository, Contexts, Quantities, Metrics, options, config, NullLogger<ProductionCommandService>.Instance);
            _sources = new(Repository, config, Contexts, NullLogger<ProductionQuantitySourceService>.Instance, new OeeProcessingGate());
        }

        public async Task ChangeSourceAsync(string source, string eventCode)
        {
            var response = await _sources.HandleAsync(new ProductionQuantitySourceBatchRequest
            {
                GatewayId = "GW", CreatedAt = 220,
                Items = [new() { EventCode = eventCode, MachineCode = "M16-01", OrderId = "ORDER", ProductCode = "PRODUCT", QuantityUpdateSource = source }]
            }, default);
            Assert.True(response.Accepted);
        }
    }
}
