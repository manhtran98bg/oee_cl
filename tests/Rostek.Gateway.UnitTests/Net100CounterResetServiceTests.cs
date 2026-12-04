using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rostek.Gateway.Application.MesSync;
using Rostek.Gateway.Application.Oee;
using Rostek.Gateway.Contracts.Configuration;
using Rostek.Gateway.Domain.Entities;
using Rostek.Gateway.UnitTests.Support;
using Xunit;

namespace Rostek.Gateway.UnitTests;

public sealed class Net100CounterResetServiceTests
{
    [Fact]
    public async Task Candidate_reset_holds_previous_actual_until_confirmation()
    {
        var fixture = Fixture();
        fixture.Repository.RawIntervals.Add(Raw(100, 1137));
        var candidate = Raw(110, 1);
        fixture.Repository.RawIntervals.Add(candidate);

        var normalized = await fixture.Service.NormalizeAsync([candidate], 110, CancellationToken.None);

        Assert.Equal(1137, Assert.Single(normalized).ShotOkTotal);
        var product = Product(fixture.Repository.Contexts.Single());
        Assert.Equal(0, product.OeeAccumulatedShotOk);
        Assert.Equal(100, product.OeeBaselineShotOkTotal);
    }

    [Fact]
    public async Task Confirmed_reset_accumulates_old_and_new_counter_segments()
    {
        var fixture = Fixture(gain: 2);
        fixture.Repository.RawIntervals.AddRange([
            Raw(100, 1137),
            Raw(110, 1)
        ]);
        var confirmation = Raw(120, 2);
        fixture.Repository.RawIntervals.Add(confirmation);

        var normalized = await fixture.Service.NormalizeAsync([confirmation], 120, CancellationToken.None);

        Assert.Equal(2, Assert.Single(normalized).ShotOkTotal);
        var context = fixture.Repository.Contexts.Single();
        var product = Product(context);
        Assert.Equal(1039, product.OeeAccumulatedShotOk);
        Assert.Equal(2, product.OeeBaselineShotOkTotal);
        Assert.Equal(120, product.OeeBaselineCapturedAt);

        var snapshotBuilder = new RealtimeSnapshotBuilder(
            fixture.Repository,
            fixture.Cache,
            new OrderQuantityCache(),
            fixture.RuntimeProvider);
        var snapshot = await snapshotBuilder.BuildAsync("GW-TEST", normalized, 120, CancellationToken.None);
        Assert.Equal(2078, Assert.Single(snapshot.Payload.Items).ActualQty);
    }

    [Fact]
    public async Task Transient_low_sample_does_not_change_accumulated_counter()
    {
        var fixture = Fixture();
        fixture.Repository.RawIntervals.AddRange([
            Raw(100, 1137),
            Raw(110, 1)
        ]);
        var recovered = Raw(120, 1138);
        fixture.Repository.RawIntervals.Add(recovered);

        var normalized = await fixture.Service.NormalizeAsync([recovered], 120, CancellationToken.None);

        Assert.Equal(1138, Assert.Single(normalized).ShotOkTotal);
        var product = Product(fixture.Repository.Contexts.Single());
        Assert.Equal(0, product.OeeAccumulatedShotOk);
        Assert.Equal(100, product.OeeBaselineShotOkTotal);
    }

    [Fact]
    public async Task Production_metrics_remain_continuous_across_confirmed_reset()
    {
        var fixture = Fixture();
        fixture.Repository.RawIntervals.AddRange([
            Raw(100, 100),
            Raw(110, 1137),
            Raw(120, 1)
        ]);
        var confirmation = Raw(130, 2);
        fixture.Repository.RawIntervals.Add(confirmation);
        var normalized = await fixture.Service.NormalizeAsync([confirmation], 130, CancellationToken.None);
        var builder = new ProductionMetricBuilder(
            fixture.Repository,
            fixture.Cache,
            Options.Create(new MesSyncOptions { ProductionMetricTimeZoneId = "Asia/Ho_Chi_Minh" }),
            NullLogger<ProductionMetricBuilder>.Instance,
            fixture.RuntimeProvider);

        var result = await builder.BuildAsync("GW-TEST", normalized, 130, CancellationToken.None);

        Assert.Equal(1039, result.Metrics.Single(item => item.BucketType == "session").ActualQty);
        Assert.Equal(1039, result.Metrics.Single(item => item.BucketType == "hour").ActualQty);
        Assert.Equal(1039, result.Metrics.Single(item => item.BucketType == "day").ActualQty);
    }

    private static TestFixture Fixture(decimal gain = 1)
    {
        var repository = new InMemoryOeeLocalRepository();
        var context = new ProductionContext
        {
            SessionId = "SESSION-001",
            Machine = "JSW-01",
            Status = "active",
            OrderId = "ORDER-001",
            ServerOrderId = "ORDER-001",
            ActivePeriodStartAt = 90,
            CurrentPlcPeriodIndex = 1,
            ProductsJson = $$"""[{"product_id":"PRODUCT-001","gain":{{gain}},"cycle_time":10,"target":1000,"oee_baseline_shot_ok_total":100,"oee_baseline_shot_ng_total":0,"oee_baseline_captured_at":90}]""",
            ExtraJson = "{}",
            BaselineRawId = "baseline",
            BaselineCapturedAt = 90,
            BaselineShotOkTotal = 100,
            BaselineShotNgTotal = 0,
            BaselineRunTimeTotalSec = 0,
            BaselineStopTimeTotalSec = 0,
            BaselineErrorTimeTotalSec = 0,
            UpdatedAt = 90
        };
        repository.Contexts.Add(context);
        var cache = new ProductionContextCache();
        cache.Replace([context]);
        var runtimeProvider = new TestRuntimeConfigurationProvider(
            Net100Configuration.Protocol,
            ("JSW-01", true));
        var service = new Net100CounterResetService(
            repository,
            cache,
            runtimeProvider,
            new Net100CounterResetRecoveryState(),
            NullLogger<Net100CounterResetService>.Instance);
        return new TestFixture(repository, cache, runtimeProvider, service);
    }

    private static OeeProductDefinition Product(ProductionContext context) =>
        Assert.Single(JsonSerializer.Deserialize<List<OeeProductDefinition>>(
            context.ProductsJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!);

    private static PlcRawInterval Raw(long readAt, long shotOk) =>
        new()
        {
            Machine = "JSW-01",
            ReadAt = readAt,
            PlcPeriodIndex = 1,
            RunState = OeeRunStates.Run,
            PeriodActive = 1,
            ShotOkTotal = shotOk,
            ShotNgTotal = 0,
            RunTimeTotalSec = readAt - 90,
            StopTimeTotalSec = 0,
            ErrorTimeTotalSec = 0,
            CycleTimeMs = 10000
        };

    private sealed record TestFixture(
        InMemoryOeeLocalRepository Repository,
        ProductionContextCache Cache,
        TestRuntimeConfigurationProvider RuntimeProvider,
        Net100CounterResetService Service);
}
