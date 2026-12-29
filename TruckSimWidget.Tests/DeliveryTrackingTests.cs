using System;
using System.Collections.Generic;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

// Identity of a delivery, odometer accumulation and the total-route estimate,
// driven by sequences of telemetry readings.
public sealed class DeliveryTrackingTests
{
    private sealed class Record : IDeliveryRecord
    {
        public string RecordId { get; init; } = "";
        public IList<string> RecordAliases { get; init; } = new List<string>();
        public IList<string> RecordTrucksBookIds { get; init; } = new List<string>();
        public DeliveryFingerprint? RecordFingerprint { get; init; }
        public string LegacyOrigin { get; init; } = "";
        public string LegacyDestination { get; init; } = "";
        public bool HasProgress { get; init; } = true;
        public System.DateTime RecordUpdatedUtc { get; init; }
    }

    private static DeliveryFingerprint Order(string cargo = "apples", uint deadline = 5000,
        string src = "berlin", string dst = "paris", string srcCompany = "tradeaux", string dstCompany = "lkwlog")
        => DeliveryFingerprint.Create(src, dst, srcCompany, dstCompany, cargo, deadline, "freight_market");

    private static DeliveryObservation Seen(DeliveryFingerprint fp, string tb = "", string legacy = "Berlin_Paris_1050",
        string current = "", string srcName = "Berlin", string dstName = "Paris")
        => new()
        {
            ConfirmedTrucksBookId = tb,
            Fingerprint = fp,
            LegacyTelemetryId = legacy,
            SourceCityName = srcName,
            DestinationCityName = dstName,
            CurrentRecordId = current
        };

    // ---------- fingerprint ----------

    [Fact]
    public void TwoCitiesAlone_AreNotAnIdentity()
    {
        var citiesOnly = DeliveryFingerprint.Create("berlin", "paris", "", "", "", 0, "");

        Assert.False(citiesOnly.IsComplete);
        Assert.False(citiesOnly.Matches(DeliveryFingerprint.Create("berlin", "paris", "", "", "", 0, "")));
    }

    [Fact]
    public void SameOrder_MatchesAndHasStableKey()
    {
        Assert.True(Order().Matches(Order()));
        Assert.Equal(Order().ToKey(), Order().ToKey());
        Assert.StartsWith("fp_", Order().ToKey());
    }

    [Theory]
    [InlineData("pears", 5000u)]   // other cargo
    [InlineData("apples", 9000u)]  // same cargo and companies, other deadline
    public void DifferentOrderBetweenSameCities_DoesNotMatch(string cargo, uint deadline)
    {
        Assert.False(Order().Matches(Order(cargo, deadline)));
        Assert.NotEqual(Order().ToKey(), Order(cargo, deadline).ToKey());
    }

    [Fact]
    public void MissingDeadlineInOneReading_StillMatchesTheSameOrder()
    {
        // A half-filled frame while a save loads must not look like another order.
        Assert.True(Order().Matches(Order(deadline: 0)));
    }

    // ---------- identity ----------

    [Fact]
    public void NoRecord_IsNewDelivery_KeyedByTrucksBookIdWhenConfirmed()
    {
        var withoutTb = DeliveryIdentityResolver.Resolve(new List<IDeliveryRecord>(), Seen(Order()));
        var withTb = DeliveryIdentityResolver.Resolve(new List<IDeliveryRecord>(), Seen(Order(), tb: "1778553643"));

        Assert.Equal(DeliveryMatchKind.New, withoutTb.Kind);
        Assert.Equal(Order().ToKey(), withoutTb.Key);
        Assert.Equal(DeliveryMatchKind.New, withTb.Kind);
        Assert.Equal("1778553643", withTb.Key);
    }

    [Fact]
    public void PlannedDistanceChange_KeepsTheSameRecord()
    {
        var records = new List<IDeliveryRecord> { new Record { RecordId = Order().ToKey(), RecordFingerprint = Order() } };

        // After a save is loaded the game reports another planned distance: the legacy key changes.
        var match = DeliveryIdentityResolver.Resolve(records, Seen(Order(), legacy: "Berlin_Paris_1187"));

        Assert.Equal(DeliveryMatchKind.Existing, match.Kind);
        Assert.Equal(Order().ToKey(), match.Key);
    }

    [Fact]
    public void TrucksBookStopsConfirming_ThenConfirmsAgain_SameRecordThroughout()
    {
        var records = new List<IDeliveryRecord>
        {
            new Record { RecordId = "1778553643", RecordFingerprint = Order(), RecordAliases = new List<string> { Order().ToKey() }, RecordTrucksBookIds = new List<string> { "1778553643" } }
        };

        var withTb = DeliveryIdentityResolver.Resolve(records, Seen(Order(), tb: "1778553643"));
        var tbSilent = DeliveryIdentityResolver.Resolve(records, Seen(Order()));
        var tbBack = DeliveryIdentityResolver.Resolve(records, Seen(Order(), tb: "1778553643"));

        Assert.All(new[] { withTb, tbSilent, tbBack }, m =>
        {
            Assert.Equal(DeliveryMatchKind.Existing, m.Kind);
            Assert.Equal("1778553643", m.Key);
        });
    }

    [Fact]
    public void RecordStartedWithoutTrucksBook_IsKeptWhenTrucksBookIdAppears()
    {
        var records = new List<IDeliveryRecord> { new Record { RecordId = Order().ToKey(), RecordFingerprint = Order() } };

        var match = DeliveryIdentityResolver.Resolve(records, Seen(Order(), tb: "1778553643"));

        Assert.Equal(DeliveryMatchKind.Existing, match.Kind);
        Assert.Equal(Order().ToKey(), match.Key); // the id is linked as an alias, the key does not move
    }

    [Fact]
    public void AnotherConfirmedTrucksBookId_DoesNotInheritProgress_EvenWhenTheOrderLooksTheSame()
    {
        // Same companies and cargo, the game reports no deadline: the fingerprints are equal.
        var order = Order(deadline: 0);
        var records = new List<IDeliveryRecord>
        {
            new Record { RecordId = "111", RecordFingerprint = order, RecordTrucksBookIds = new List<string> { "111" } }
        };

        var match = DeliveryIdentityResolver.Resolve(records, Seen(Order(deadline: 0), tb: "222", current: "111"));

        Assert.Equal(DeliveryMatchKind.New, match.Kind);
        Assert.Equal("222", match.Key);
        Assert.False(match.TrucksBookIdRejected);
    }

    [Fact]
    public void AnotherConfirmedTrucksBookId_DoesNotAdoptALegacyRecordKeyedByAnotherId()
    {
        // Records of older versions were keyed by the TrucksBook id itself.
        var records = new List<IDeliveryRecord>
        {
            new Record { RecordId = "111", LegacyOrigin = "Berlin", LegacyDestination = "Paris", RecordTrucksBookIds = new List<string> { "111" } }
        };

        var match = DeliveryIdentityResolver.Resolve(records, Seen(Order(), tb: "222", current: "111"));

        Assert.Equal(DeliveryMatchKind.New, match.Kind);
        Assert.Equal("222", match.Key);
    }

    [Fact]
    public void TrucksBookJoiningInTheMiddle_AddsItsFirstIdToTheSameDelivery()
    {
        // Started without TrucksBook: the record has no TrucksBook id yet.
        var records = new List<IDeliveryRecord> { new Record { RecordId = Order(deadline: 0).ToKey(), RecordFingerprint = Order(deadline: 0) } };

        var match = DeliveryIdentityResolver.Resolve(records, Seen(Order(deadline: 0), tb: "222"));

        Assert.Equal(DeliveryMatchKind.Existing, match.Kind);
        Assert.Equal(Order(deadline: 0).ToKey(), match.Key);
    }

    [Fact]
    public void SameTrucksBookId_WithoutTrucksBookConfirmation_StillFindsTheRecordByTheOrder()
    {
        var order = Order(deadline: 0);
        var records = new List<IDeliveryRecord>
        {
            new Record { RecordId = "111", RecordFingerprint = order, RecordTrucksBookIds = new List<string> { "111" } }
        };

        // TrucksBook is silent for a moment: no id to compare, the order itself decides.
        var match = DeliveryIdentityResolver.Resolve(records, Seen(Order(deadline: 0)));

        Assert.Equal(DeliveryMatchKind.Existing, match.Kind);
        Assert.Equal("111", match.Key);
    }

    [Fact]
    public void TwoOrdersBetweenSameCities_GetSeparateRecords()
    {
        var first = Order("apples", 5000);
        var second = Order("apples", 9000);
        var records = new List<IDeliveryRecord> { new Record { RecordId = first.ToKey(), RecordFingerprint = first } };

        var match = DeliveryIdentityResolver.Resolve(records, Seen(second, current: first.ToKey()));

        Assert.Equal(DeliveryMatchKind.New, match.Kind);
        Assert.NotEqual(first.ToKey(), match.Key);
    }

    [Fact]
    public void StaleTrucksBookIdOfPreviousOrder_IsNotUsedForTheNextOrder()
    {
        var previous = Order("apples", 5000);
        var next = Order("steel", 7000, src: "paris", dst: "lyon");
        var records = new List<IDeliveryRecord> { new Record { RecordId = "111", RecordFingerprint = previous } };

        var match = DeliveryIdentityResolver.Resolve(records, Seen(next, tb: "111", legacy: "Paris_Lyon_460", srcName: "Paris", dstName: "Lyon"));

        Assert.Equal(DeliveryMatchKind.New, match.Kind);
        Assert.Equal(next.ToKey(), match.Key);
        Assert.True(match.TrucksBookIdRejected);
    }

    [Fact]
    public void IncompleteTelemetry_IsAmbiguous_NotANewDelivery()
    {
        var records = new List<IDeliveryRecord> { new Record { RecordId = Order().ToKey(), RecordFingerprint = Order() } };
        var halfLoaded = DeliveryFingerprint.Create("berlin", "paris", "", "", "", 0, "");

        var match = DeliveryIdentityResolver.Resolve(records, Seen(halfLoaded, current: Order().ToKey()));

        Assert.Equal(DeliveryMatchKind.Ambiguous, match.Kind);
        Assert.Equal("", match.Key);
    }

    [Fact]
    public void LegacyRecord_IsAdoptedByItsOldKey()
    {
        var records = new List<IDeliveryRecord> { new Record { RecordId = "Berlin_Paris_1050", LegacyOrigin = "Berlin", LegacyDestination = "Paris" } };

        var match = DeliveryIdentityResolver.Resolve(records, Seen(Order(), legacy: "Berlin_Paris_1050"));

        Assert.Equal(DeliveryMatchKind.Existing, match.Kind);
        Assert.Equal("Berlin_Paris_1050", match.Key);
    }

    [Fact]
    public void LegacyRecord_WithChangedPlannedDistance_IsAdoptedOnlyAsTheTrackedRoute()
    {
        var records = new List<IDeliveryRecord> { new Record { RecordId = "Berlin_Paris_1050", LegacyOrigin = "Berlin", LegacyDestination = "Paris" } };

        var tracked = DeliveryIdentityResolver.Resolve(records, Seen(Order(), legacy: "Berlin_Paris_1187", current: "Berlin_Paris_1050"));
        var notTracked = DeliveryIdentityResolver.Resolve(records, Seen(Order(), legacy: "Berlin_Paris_1187", current: ""));
        var otherRoute = DeliveryIdentityResolver.Resolve(records,
            Seen(Order(src: "berlin", dst: "lyon"), legacy: "Berlin_Lyon_900", current: "Berlin_Paris_1050", dstName: "Lyon"));

        Assert.Equal(DeliveryMatchKind.Existing, tracked.Kind);
        Assert.Equal(DeliveryMatchKind.New, notTracked.Kind);
        Assert.Equal(DeliveryMatchKind.New, otherRoute.Kind);
    }

    // ---------- odometer ----------

    [Fact]
    public void NormalDriving_CountsEveryStep_FirstReadingIsOnlyABase()
    {
        var odo = new OdometerAccumulator();
        double driven = 0;
        long t = 1000;

        driven += odo.Sample(1000.00, 80, t, counting: true);          // base
        for (int i = 1; i <= 100; i++) driven += odo.Sample(1000.00 + i * 0.0022, 80, t += 100, counting: true);

        Assert.Equal(0.22, driven, 3);
        Assert.Equal(OdometerDeltaResult.Counted, odo.LastResult);
    }

    [Fact]
    public void MapScaledOdometerSteps_AtHighwaySpeed_AreAllCounted()
    {
        // Steps seen in a real ATS session: the odometer counts map distance, about 20 times
        // more than speed × time (60-82 m in ~100 ms at 104-113 km/h).
        var odo = new OdometerAccumulator();
        double odometer = 48794.0, driven = 0, expected = 0;
        long t = 0;
        odo.Sample(odometer, 111, t, true);

        double[] stepsM = { 70, 74, 59, 59, 74, 63, 63, 70, 82, 74, 63, 63, 66, 59, 66 };
        long[] gapsMs = { 109, 94, 109, 94, 109, 109, 94, 109, 109, 109, 94, 94, 109, 94, 109 };
        for (int i = 0; i < stepsM.Length; i++)
        {
            odometer += stepsM[i] / 1000.0;
            expected += stepsM[i] / 1000.0;
            driven += odo.Sample(odometer, 104 + i % 10, t += gapsMs[i], true);
            Assert.Equal(OdometerDeltaResult.Counted, odo.LastResult);
        }

        Assert.Equal(expected, driven, 6);
    }

    [Fact]
    public void LoadingEarlierSave_KeepsDistance_AndCountsTheRedrivenStretch()
    {
        var odo = new OdometerAccumulator();
        double driven = 0;
        long t = 0;

        odo.Sample(5000.0, 80, t, true);
        for (int i = 1; i <= 50; i++) driven += odo.Sample(5000.0 + i * 0.002, 80, t += 100, true);   // +0.1 km
        Assert.Equal(0.1, driven, 3);

        // Earlier save: the odometer is 30 km lower. The step across the break is zero.
        driven += odo.Sample(4970.0, 0, t += 100, true);
        Assert.Equal(OdometerDeltaResult.WentBack, odo.LastResult);
        Assert.Equal(0.1, driven, 3);

        // The same stretch driven again is really driven: it counts.
        for (int i = 1; i <= 50; i++) driven += odo.Sample(4970.0 + i * 0.002, 80, t += 100, true);
        Assert.Equal(0.2, driven, 3);
    }

    [Fact]
    public void GapInTelemetry_AndOdometerJump_AddNothing()
    {
        var odo = new OdometerAccumulator();
        long t = 0;
        odo.Sample(100.0, 80, t, true);

        double afterGap = odo.Sample(100.5, 80, t += 60_000, true);   // menu / loading for a minute
        Assert.Equal(0, afterGap);
        Assert.Equal(OdometerDeltaResult.Gap, odo.LastResult);

        double jump = odo.Sample(400.5, 80, t += 100, true);          // +300 km in one reading
        Assert.Equal(0, jump);
        Assert.Equal(OdometerDeltaResult.Implausible, odo.LastResult);

        double next = odo.Sample(400.5022, 80, t += 100, true);       // the jump became the new base
        Assert.Equal(0.0022, next, 4);
    }

    [Fact]
    public void DrivingWithoutCargoOrWhilePaused_IsNotCounted()
    {
        var odo = new OdometerAccumulator();
        long t = 0;
        odo.Sample(100.0, 80, t, true);

        // Trailer dropped / order paused: the truck drives 5 km.
        for (int i = 1; i <= 10; i++) Assert.Equal(0, odo.Sample(100.0 + i * 0.5, 80, t += 100, counting: false));

        // Cargo back: the first reading is a base, nothing from the pause is added.
        Assert.Equal(0, odo.Sample(105.0, 80, t += 100, true));
        Assert.Equal(0.002, odo.Sample(105.002, 80, t += 100, true), 4);
    }

    [Fact]
    public void Teleport_AddsNothing()
    {
        var odo = new OdometerAccumulator();
        odo.Sample(100.0, 60, 0, true);

        Assert.Equal(0, odo.Sample(100.002, 60, 100, true, teleported: true));
        Assert.Equal(OdometerDeltaResult.Teleport, odo.LastResult);
    }

    // ---------- total route ----------

    /// <summary>Drives with a live GPS: the remainder goes down by what is driven.</summary>
    private static double DriveLive(RouteTotalEstimator route, ref double driven, ref double remaining, ref long t, double km, double plannedKm)
    {
        double total = 0;
        int steps = (int)Math.Ceiling(km / 0.05);
        for (int i = 0; i < steps; i++)
        {
            driven += 0.05;
            remaining -= 0.05;
            total = route.Update(driven, remaining, plannedKm, t += 100);
        }
        return total;
    }

    [Fact]
    public void Rerouting_ChangesTotalInBothDirections()
    {
        var route = new RouteTotalEstimator();
        long t = 0;

        Assert.Equal(1050, route.Update(0, 1050, 1050, t), 1);
        Assert.Equal(1050, route.Update(100, 950, 1050, t += 1000), 1);
        // A waypoint makes the route longer...
        Assert.Equal(1250, route.Update(100, 1150, 1050, t += 1000), 1);
        // ...and a shortcut makes it shorter than the original plan.
        Assert.Equal(980, route.Update(100, 880, 1050, t += 1000), 1);
        Assert.Equal(1050, route.PlannedKm, 1); // the original job distance is kept apart
    }

    [Fact]
    public void Rerouting_AfterARollbackWasConfirmed_StillWorksInBothDirections()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        double driven = 300, remaining = 350;
        route.Update(driven, remaining, 500, t);                 // 650 km
        route.NotifyDiscontinuity();
        DriveLive(route, ref driven, ref remaining, ref t, 0.5, 500);
        Assert.True(route.GpsReady);

        Assert.Equal(driven + 420, route.Update(driven, 420, 500, t += 1000), 1);   // longer
        Assert.Equal(driven + 180, route.Update(driven, 180, 500, t += 1000), 1);   // shorter
    }

    [Fact]
    public void ShortBlipOfZero_KeepsTheGpsTrusted_LongSilenceHoldsLastEstimate()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        route.Update(100, 1150, 1050, t);                       // rerouted: 1250 km

        // One or two empty frames.
        Assert.Equal(1250, route.Update(100, 0, 1050, t += 100), 1);
        Assert.Equal(1250, route.Update(100, 0, 1050, t += 200), 1);
        Assert.True(route.GpsReady);
        Assert.Equal(1230, route.Update(100, 1130, 1050, t += 100), 1);   // back at once, new route accepted

        // The GPS stays silent: the last estimate is held, not the 1050 km plan.
        Assert.Equal(1230, route.Update(100, 0, 1050, t += 100), 1);
        Assert.Equal(1230, route.Update(100, 0, 1050, t += 5000), 1);
        Assert.False(route.GpsReady);
    }

    [Fact]
    public void AfterRollback_StableOutdatedGps_NeverReplacesTheEstimate()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        route.Update(300, 350, 500, t);                         // custom route: 650 km total
        route.NotifyDiscontinuity();                            // earlier save loaded

        // The game keeps showing the remainder of the original route (200 km => 500 km total).
        // It is perfectly stable for a long time, well beyond three seconds.
        for (int i = 0; i < 300; i++)
            Assert.Equal(650, route.Update(300, 200, 500, t += 100), 1);
        Assert.False(route.GpsReady);

        // Even while the truck drives, a remainder that does not move is not current.
        double driven = 300;
        for (int i = 0; i < 40; i++)
        {
            driven += 0.05;
            Assert.Equal(650, route.Update(driven, 200, 500, t += 100), 1);
        }
        Assert.False(route.GpsReady);
    }

    [Fact]
    public void AfterRollback_GpsThatFollowsTheTruck_IsTrustedAgain()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        route.Update(300, 350, 500, t);                         // 650 km
        route.NotifyDiscontinuity();                            // save from 40 km earlier loaded

        // Zero while loading, then the live route: 390 km left, the driven distance is kept.
        Assert.Equal(650, route.Update(300, 0, 500, t += 500), 1);
        Assert.Equal(650, route.Update(300, 390, 500, t += 500), 1);       // standing still: not proven yet
        Assert.Equal(650, route.Update(300, 390, 500, t += 5000), 1);
        Assert.False(route.GpsReady);

        double driven = 300, remaining = 390;
        double total = DriveLive(route, ref driven, ref remaining, ref t, 0.5, 500);

        Assert.True(route.GpsReady);
        Assert.Equal(690, total, 1);                            // driven 300.5 + 389.5 left: the re-driven stretch counts
    }

    [Fact]
    public void AfterRollback_BriefOriginalRoute_ThenTheRealOne_OnlyTheRealOneIsAccepted()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        route.Update(300, 350, 500, t);                         // 650 km
        route.NotifyDiscontinuity();

        double driven = 300;
        // Original route for a moment while already rolling...
        Assert.Equal(650, route.Update(driven += 0.05, 200, 500, t += 100), 1);
        Assert.Equal(650, route.Update(driven += 0.05, 199.95, 500, t += 100), 1);
        // ...then the custom route is back: the remainder jumps, the check starts over.
        double remaining = 349.9;
        Assert.Equal(650, route.Update(driven, remaining, 500, t += 100), 1);
        double total = DriveLive(route, ref driven, ref remaining, ref t, 0.4, 500);

        Assert.True(route.GpsReady);
        Assert.Equal(650, total, 1);
    }

    [Fact]
    public void SingleZeroFrameOneKilometreBeforeTheFinish_DoesNotEndTheRoute()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        Assert.Equal(500, route.Update(499.0, 1.0, 500, t), 1);

        double duringZero = route.Update(499.01, 0, 500, t += 100);     // one empty frame
        double afterZero = route.Update(499.02, 0.98, 500, t += 100);

        Assert.Equal(500, duringZero, 2);
        Assert.Equal(500, afterZero, 2);
        Assert.True(route.GpsReady);
        Assert.Equal(0.98, route.LastRemainingKm, 2);
    }

    [Fact]
    public void RealFinish_ZeroThatLastsNearTheDestination_MakesTotalEqualDriven()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        route.Update(499.0, 1.0, 500, t);

        Assert.Equal(500, route.Update(499.2, 0, 500, t += 100), 2);     // not yet
        Assert.Equal(500, route.Update(499.4, 0, 500, t += 1000), 2);
        double atFinish = route.Update(499.6, 0, 500, t += 1000);        // zero for 2 s, 1 km before the end

        Assert.Equal(499.6, atFinish, 2);
        Assert.Equal(0, route.LastRemainingKm);
        Assert.Equal(499.7, route.Update(499.7, 0, 500, t += 100), 2);   // stays "driven" afterwards
    }

    [Fact]
    public void RealFinish_DrivingTheRestOfTheWay_EndsTheRouteWithoutWaiting()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        route.Update(499.0, 1.0, 500, t);

        double atFinish = route.Update(499.95, 0, 500, t += 300);        // the last kilometre was driven

        Assert.Equal(499.95, atFinish, 2);
    }

    [Fact]
    public void ZeroFarFromTheDestination_IsNeverTheFinish()
    {
        var route = new RouteTotalEstimator();
        long t = 0;
        route.Update(100, 400, 500, t);

        Assert.Equal(500, route.Update(100, 0, 500, t += 100), 1);
        Assert.Equal(500, route.Update(100, 0, 500, t += 60_000), 1);
    }

    [Fact]
    public void RestoredSnapshot_HoldsSavedTotal_WithDrivenAsLowerBound()
    {
        var route = new RouteTotalEstimator();
        route.Restore(plannedKm: 1050, lastTotalKm: 1250, lastRemainingKm: 900);

        Assert.Equal(1250, route.Update(350, 0, 1050, 0), 1);       // GPS not there yet
        Assert.Equal(1250, route.Update(350, 700, 1050, 100), 1);   // a value alone proves nothing
        Assert.Equal(1250, route.Update(350, 700, 1050, 60_000), 1);
        Assert.Equal(1300, route.Update(1300, 0, 1050, 60_100), 1); // never below what was driven
    }

    [Fact]
    public void OrderWithoutAnyEstimate_FallsBackToThePlan()
    {
        var route = new RouteTotalEstimator();

        Assert.Equal(1050, route.Update(0, 0, 1050, 0), 1);
        Assert.Equal(1060, route.Update(1060, 0, 1050, 100), 1);
    }

    // ---------- cancel event ----------

    private static CancelDecision Settle(CancelEventReview review, ref long t, bool onJob, bool? trackedShown)
    {
        var decision = CancelDecision.Pending;
        for (int i = 0; i < 20 && decision == CancelDecision.Pending; i++)
            decision = review.Observe(t += 100, onJob, trackedShown);
        return decision;
    }

    [Fact]
    public void CancelEvent_FollowedByALoadedSave_IsNotApplied()
    {
        var review = new CancelEventReview();
        long t = 100_000;
        review.Open("job", t);
        Assert.Equal(CancelDecision.Pending, review.Observe(t += 100, onJob: false, trackedOrderShown: null));

        review.NoteBreak(t += 3000);    // the first reading after loading: odometer went back / gap
        var decision = review.Observe(t += 100, onJob: false, trackedOrderShown: null);

        Assert.Equal(CancelDecision.Rejected, decision);
        Assert.False(review.IsOpen);
    }

    [Fact]
    public void CancelEvent_RightAfterALoadedSaveOrReconnect_IsNotApplied()
    {
        var review = new CancelEventReview();
        long t = 100_000;
        review.NoteBreak(t);
        review.Open("job", t += 4000);

        Assert.Equal(CancelDecision.Rejected, Settle(review, ref t, onJob: false, trackedShown: false));
    }

    [Fact]
    public void LateCancelOfThePreviousOrder_IsNotApplied_WhileTheTrackedOrderIsStillActive()
    {
        var review = new CancelEventReview();
        long t = 100_000;
        review.Open("current-job", t);

        Assert.Equal(CancelDecision.Rejected, Settle(review, ref t, onJob: true, trackedShown: true));
        Assert.Contains("still active", review.LastReason);
    }

    [Theory]
    [InlineData(false, null)]    // the game shows no job
    [InlineData(false, false)]
    [InlineData(true, false)]    // the game already shows another order
    public void RealCancelOfTheTrackedOrder_IsConfirmed_OnlyAfterContinuousTelemetry(bool onJob, bool? trackedShown)
    {
        var review = new CancelEventReview();
        long t = 100_000;
        review.NoteBreak(t - 60_000);   // an old break does not matter
        review.Open("job", t);

        // Not decided from the first readings.
        Assert.Equal(CancelDecision.Pending, review.Observe(t += 100, onJob, trackedShown));
        Assert.Equal(CancelDecision.Pending, review.Observe(t += 100, onJob, trackedShown));

        Assert.Equal(CancelDecision.Confirmed, Settle(review, ref t, onJob, trackedShown));
    }

    [Fact]
    public void UnknownOrderInTheGame_KeepsWaiting_UntilItBecomesClear()
    {
        var review = new CancelEventReview();
        long t = 100_000;
        review.Open("job", t);

        for (int i = 0; i < 100; i++)
            Assert.Equal(CancelDecision.Pending, review.Observe(t += 100, onJob: true, trackedOrderShown: null));
        Assert.True(review.IsOpen);

        Assert.Equal(CancelDecision.Rejected, review.Observe(t += 100, onJob: true, trackedOrderShown: true));
    }

    // ---------- units ----------

    [Fact]
    public void LegacyDrivenDistance_IsMilesForAts_KilometresForEts()
    {
        Assert.Equal(100.0, DeliveryUnits.LegacyDrivenToKm(62.1371, isAts: true), 2);
        Assert.Equal(62.1371, DeliveryUnits.LegacyDrivenToKm(62.1371, isAts: false), 4);
        Assert.Equal(0, DeliveryUnits.LegacyDrivenToKm(-5, isAts: true));
    }

    // ---------- odometer allowance span ----------

    [Fact]
    public void OdometerStep_AfterSeveralIdenticalReadings_UsesTimeSinceLastChange()
    {
        var odo = new OdometerAccumulator();
        long t = 0;
        odo.Sample(1000.0, 90, t, counting: true);

        // 19 readings with no odometer change (950 ms at 90 km/h), then a 0.08 km step on the 20th reading (1000 ms since change).
        // Under a 50 ms single-reading window 0.08 km would be rejected as Implausible; across 1000 ms it is plausible.
        for (int i = 1; i < 20; i++)
        {
            Assert.Equal(0, odo.Sample(1000.0, 90, t += 50, counting: true));
            Assert.Equal(OdometerDeltaResult.NotMoved, odo.LastResult);
        }

        double added = odo.Sample(1000.08, 90, t += 50, counting: true);
        Assert.Equal(0.08, added, 4);
        Assert.Equal(OdometerDeltaResult.Counted, odo.LastResult);
    }

    // ---------- job events (delivered / paused / resumed) ----------

    [Fact]
    public void JobEventTracker_OnlyJobDeliveredRisingEdge_IsDelivered_NeverJobFinishedAlone()
    {
        var tracker = new JobEventTracker();
        long t = 0;
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, false, false, false), t));
        t += 4000;

        // JobFinished turns on without JobDelivered: never Delivered.
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, false, true, false, false), t));

        // Rising edge of JobDelivered: Delivered.
        Assert.Equal(JobEvent.Delivered, tracker.Observe(new JobFlags(true, false, true, true, false), t += 100));
        // Staying on is not a second delivery.
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, false, true, true, false), t += 100));
    }

    [Fact]
    public void JobEventTracker_StaleFlagsAtConnectOrAfterGap_AreIgnored()
    {
        var tracker = new JobEventTracker();
        long t = 10_000;

        // First reading already has JobDelivered = true and JobFinished = true.
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, true, true, false), t));
        // Even a pulse inside ConnectQuietMs is ignored.
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, true, false, false), t += 500));
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, true, true, false), t += 500));

        // After quiet window, a telemetry gap (> 5000 ms) also resets the base and starts a new quiet window.
        t += 5000;
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, false, false, false), t));
        t += 7000; // gap > MaxSampleGapMs
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, true, true, false), t));
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, true, false, false), t += 500));
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, true, true, true, false), t += 500));
    }

    [Fact]
    public void JobEventTracker_OrderPauseAndResume_RequiresConfirmWindowAndExcludesCancelOrDelivery()
    {
        var tracker = new JobEventTracker();
        long t = 0;
        tracker.Observe(new JobFlags(true, true, false, false, false), t);
        t += 4000;

        // JobFinished rises, OnJob drops, no delivered/cancelled: pending pause.
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, false, true, false, false), t));
        Assert.True(tracker.PausePending);
        Assert.False(tracker.IsPaused);

        // Before 2000 ms: still pending.
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, false, true, false, false), t += 1500));
        Assert.True(tracker.PausePending);

        // At 2000 ms: confirmed Paused.
        Assert.Equal(JobEvent.Paused, tracker.Observe(new JobFlags(true, false, true, false, false), t += 600));
        Assert.True(tracker.IsPaused);
        Assert.False(tracker.PausePending);

        // OnJob turns back on (even if JobFinished stays true): Resumed.
        Assert.Equal(JobEvent.Resumed, tracker.Observe(new JobFlags(true, true, true, false, false), t += 1000));
        Assert.False(tracker.IsPaused);
    }

    [Fact]
    public void JobEventTracker_CancelDuringPendingPause_AbortsPause()
    {
        var tracker = new JobEventTracker();
        long t = 0;
        tracker.Observe(new JobFlags(true, true, false, false, false), t);
        t += 4000;

        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, false, true, false, false), t));
        Assert.True(tracker.PausePending);

        // JobCancelled arrives before PauseConfirmMs: not a pause.
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, false, true, false, true), t += 500));
        Assert.False(tracker.PausePending);
        Assert.Equal(JobEvent.None, tracker.Observe(new JobFlags(true, false, true, false, false), t += 2500));
        Assert.False(tracker.IsPaused);
    }

    // ---------- odometer ledger & rollback ----------

    [Fact]
    public void OdometerLedger_MidTripSaveLoad_KeepsDistanceAndCountsOnFromLoadedOdometer()
    {
        var ledger = new OdometerLedger();
        ledger.Add(70000.0, 70002.0, "volvo|TSW001");
        ledger.Add(70002.0, 70003.5, "volvo|TSW001");
        Assert.Equal(3.5, ledger.TotalKm, 3);
        Assert.Equal(70000.0, ledger.LoadOdometerKm, 3);

        // First two readings below EndOdometerKm are pending confirmation.
        Assert.Equal(LedgerReading.RollbackPending, ledger.Observe(70002.0, "volvo|TSW001"));
        Assert.True(ledger.RollbackPending);
        Assert.Equal(LedgerReading.RollbackPending, ledger.Observe(70002.0, "volvo|TSW001"));

        // 3rd reading confirms the earlier save: the distance stays.
        Assert.Equal(LedgerReading.RolledBack, ledger.Observe(70002.0, "volvo|TSW001"));
        Assert.False(ledger.RollbackPending);
        Assert.Equal(3.5, ledger.TotalKm, 3);

        // Driving on from the loaded odometer adds to it.
        ledger.Add(70002.0, 70003.0, "volvo|TSW001");
        Assert.Equal(4.5, ledger.TotalKm, 3);
        Assert.Equal(LedgerReading.None, ledger.Observe(70003.0, "volvo|TSW001"));
    }

    [Fact]
    public void OdometerLedger_SaveFromPickupLoaded_KeepsDistance()
    {
        var ledger = new OdometerLedger { LoadOdometerKm = 70000.5 };
        ledger.Add(70000.5, 70001.5, "volvo|TSW001");

        Assert.Equal(LedgerReading.RollbackPending, ledger.Observe(70000.3, "volvo|TSW001"));
        Assert.Equal(LedgerReading.RollbackPending, ledger.Observe(70000.3, "volvo|TSW001"));
        Assert.Equal(LedgerReading.RolledBack, ledger.Observe(70000.3, "volvo|TSW001"));

        Assert.Equal(1.0, ledger.TotalKm, 3);
    }

    [Fact]
    public void OdometerLedger_TruckSwitch_RebasesDistanceIntoCarriedKm()
    {
        var ledger = new OdometerLedger();
        ledger.Add(70000.0, 70005.0, "volvo|TSW001");
        Assert.Equal(5.0, ledger.TotalKm, 3);

        // Switching to a truck with a much lower odometer keeps the 5 km in CarriedKm instead of rolling back.
        Assert.Equal(LedgerReading.Rebased, ledger.Observe(12000.0, "scania|TSW002"));
        Assert.Equal(5.0, ledger.TotalKm, 3);
        Assert.Equal(5.0, ledger.CarriedKm, 3);
        Assert.Empty(ledger.Spans);

        ledger.Add(12000.0, 12003.0, "scania|TSW002");
        Assert.Equal(8.0, ledger.TotalKm, 3);
    }
}
