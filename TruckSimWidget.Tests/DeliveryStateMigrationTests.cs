using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Controls;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

// The real load / restore / save / cancel code of MainWindow, run against a temporary folder:
// old snapshots of both games, repeated migration, protection of the last usable snapshot.
public sealed class DeliveryStateMigrationTests : IDisposable
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tsw-tests-" + Guid.NewGuid().ToString("N"));

    public DeliveryStateMigrationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // ---------- harness ----------

    private MainWindow CreateWindow(string game)
    {
        // No application startup, services or user files: only the fields the delivery code uses.
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        foreach (var field in typeof(MainWindow).GetFields(Any))
        {
            if (field.FieldType == typeof(TextBlock)) field.SetValue(window, new TextBlock());
            if (field.FieldType == typeof(Grid)) field.SetValue(window, new Grid());
            if (field.FieldType == typeof(StackPanel)) field.SetValue(window, new StackPanel());
        }
        Set(window, "<ActiveAccentMode>k__BackingField", "standard");
        Set(window, "_currentGame", Enum.Parse(typeof(MainWindow).GetNestedType("GameType", BindingFlags.NonPublic)!, game));
        Set(window, "_deliveryTimer", new DeliveryActiveTimer());
        Set(window, "_tripFines", new List<TripFine>());
        Set(window, "_cancelledJobs", new HashSet<string>());
        Set(window, "_jobStates", new Dictionary<string, MainWindow.JobState>());
        Set(window, "_odo", new OdometerAccumulator());
        Set(window, "_routeTotal", new RouteTotalEstimator());
        Set(window, "_cancelReview", new CancelEventReview());
        Set(window, "_jobEvents", new JobEventTracker());
        Set(window, "_kmLedger", new OdometerLedger());
        Set(window, "_kmLedgerRecordId", "");
        Set(window, "_ets2CityTranslations", new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));
        Set(window, "_atsCityTranslations", new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));
        // Never the user's real logbook: every test gets its own folder.
        window._tripLogbookOverride = new TripLogbookService(Path.Combine(_root, "logbook"));
        Set(window, "uiLanguage", "en");
        Set(window, "appLogFilePath", Path.Combine(_root, "test.log"));
        Set(window, "stateFilePath", Path.Combine(_root, "state.dat"));
        window._gameStateRootOverride = _root;
        return window;
    }

    private string GameFolder(string game)
    {
        string folder = Path.Combine(_root, game == "Ats" ? "ATS" : "ETS");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static Dictionary<string, MainWindow.JobState> States(MainWindow window) =>
        (Dictionary<string, MainWindow.JobState>)Get(window, "_jobStates");

    private static void LoadGame(MainWindow window, string game, string folder)
    {
        var gameType = typeof(MainWindow).GetNestedType("GameType", BindingFlags.NonPublic)!;
        var method = typeof(MainWindow).GetMethod("LoadGameState", Any, null, new[] { gameType, typeof(string) }, null)!;
        method.Invoke(window, new[] { Enum.Parse(gameType, game), (object)folder });
    }

    private static object Get(object target, string name) => target.GetType().GetField(name, Any)!.GetValue(target)!;
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, Any)!.SetValue(target, value);
    private static void Invoke(object target, string name, params object[] args)
    {
        try
        {
            var method = target.GetType().GetMethod(name, Any)!;
            var parameters = method.GetParameters();
            if (args.Length < parameters.Length)
            {
                var full = new object?[parameters.Length];
                Array.Copy(args, full, args.Length);
                for (int i = args.Length; i < parameters.Length; i++) full[i] = parameters[i].DefaultValue;
                method.Invoke(target, full);
            }
            else
            {
                method.Invoke(target, args);
            }
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>A job file exactly as versions before the kilometre fields wrote it.</summary>
    private void WriteLegacyJobFile(string game, string id, float drivenInGameUnit)
    {
        string json = JsonSerializer.Serialize(new
        {
            TelemetryId = id,
            DrivenDistance = drivenInGameUnit,
            MaxSpeedKmh = 88,
            IsRace = false,
            CargoWasLoaded = true,
            LastNavDistWithTrailer = 250000f,
            TripData = new { Origin = "Berlin", Destination = "Paris", CargoName = "Apples", PlannedDistKm = 1050f, TrackingActive = true, ActiveDurationTicks = 987654L, MaxSpeedKmh = 91f }
        });
        File.WriteAllText(Path.Combine(GameFolder(game), $"job_{id}.json"), json);
    }

    // ---------- old snapshots ----------

    [Theory]
    [InlineData("Ets", "ets:Berlin_Paris_1050", 62.1371f, 62.1371)]   // ETS2 stored kilometres
    [InlineData("Ats", "ats:Berlin_Paris_1050", 62.1371f, 100.0)]     // ATS stored miles
    public void OldActiveDelivery_IsRestoredInKilometres_AndRepeatingTheMigrationChangesNothing(string game, string key, float stored, double expectedKm)
    {
        RunSta(() =>
        {
            WriteLegacyJobFile(game, "Berlin_Paris_1050", stored);
            var window = CreateWindow(game);

            LoadGame(window, game, GameFolder(game));
            LoadGame(window, game, GameFolder(game));          // second pass: same result

            var record = States(window)[key];
            Assert.Equal(expectedKm, record.DrivenKm, 2);
            Assert.Equal(MainWindow.JobState.CurrentSchema, record.SchemaVersion);
            Assert.Equal(1050, record.PlannedKm, 1);
            Assert.Equal("Berlin_Paris_1050", Get(window, game == "Ats" ? "_lastJobIdAts" : "_lastJobIdEts"));

            // Telemetry confirms the delivery: progress, timer and trip statistics come back.
            Set(window, "_awaitingTelemetryJob", false);
            Invoke(window, "LoadOrInitJobState", "Berlin_Paris_1050", false);
            Assert.Equal(expectedKm, (double)Get(window, "_jobDrivenKm"), 2);
            Assert.True((bool)Get(window, "_cargoWasLoaded"));
            Assert.Equal(88, Get(window, "maxSpeedKmh"));
            Assert.Equal("Apples", Get(window, "_tripCargoName"));
            Assert.True((bool)Get(window, "_tripTrackingActive"));
            Assert.Equal(987654L, ((DeliveryActiveTimer)Get(window, "_deliveryTimer")).GetTicks());

            // Saved again in the new format; a fresh start reads the same distance (no second conversion).
            Invoke(window, "SaveJobState");
            var reopened = CreateWindow(game);
            LoadGame(reopened, game, GameFolder(game));
            Assert.Equal(expectedKm, States(reopened)[key].DrivenKm, 2);
            Assert.Equal(stored, States(reopened)[key].DrivenDistance, 2);   // still readable by an older version
        });
    }

    [Fact]
    public void RestoredDelivery_HoldsTheSavedTotal_UntilGpsIsBack()
    {
        RunSta(() =>
        {
            var window = CreateWindow("Ets");
            States(window)["ets:job"] = new MainWindow.JobState
            {
                SchemaVersion = MainWindow.JobState.CurrentSchema,
                TelemetryId = "job",
                CargoWasLoaded = true,
                DrivenKm = 300,
                PlannedKm = 1050,
                LastTotalKm = 1250,
                LastNavRemainingKm = 950
            };
            Set(window, "_lastJobIdEts", "job");
            Set(window, "_awaitingTelemetryJob", false);

            Invoke(window, "LoadOrInitJobState", "job", false);

            var route = (RouteTotalEstimator)Get(window, "_routeTotal");
            Assert.Equal(1250, route.Update(300, 0, 1050, 0), 1);   // GPS still silent: not the 1050 km plan
            Assert.False(((OdometerAccumulator)Get(window, "_odo")).HasBase);
        });
    }

    // ---------- protection of the snapshot ----------

    [Fact]
    public void EmptyRuntimeValues_DoNotReplaceTheStoredDelivery()
    {
        RunSta(() =>
        {
            var window = CreateWindow("Ets");
            var saved = new MainWindow.JobState { SchemaVersion = 2, TelemetryId = "job", CargoWasLoaded = true, DrivenKm = 420, LastTotalKm = 900 };
            States(window)["ets:job"] = saved;
            Set(window, "_lastJobIdEts", "job");
            Set(window, "_awaitingTelemetryJob", false);

            // Menu / half-restored session: counters are blank, cargo flag is off.
            Set(window, "_jobDrivenKm", 0.0);
            Set(window, "_cargoWasLoaded", false);
            Invoke(window, "SaveJobState");

            Assert.Same(saved, States(window)["ets:job"]);
            Assert.Equal(420, States(window)["ets:job"].DrivenKm);
            Assert.False(File.Exists(Path.Combine(GameFolder("Ets"), "job_job.json")));
        });
    }

    [Fact]
    public void DistanceOfOneDelivery_NeverGoesDown()
    {
        RunSta(() =>
        {
            var window = CreateWindow("Ets");
            States(window)["ets:job"] = new MainWindow.JobState { SchemaVersion = 2, TelemetryId = "job", CargoWasLoaded = true, DrivenKm = 420 };
            Set(window, "_lastJobIdEts", "job");
            Set(window, "_awaitingTelemetryJob", false);

            Set(window, "_cargoWasLoaded", true);
            Set(window, "_jobDrivenKm", 15.0);                // stale, smaller runtime value
            Invoke(window, "SaveJobState");

            Assert.Equal(420, States(window)["ets:job"].DrivenKm);
            Assert.Equal(420, (double)Get(window, "_jobDrivenKm"));
        });
    }

    [Fact]
    public void AnotherDelivery_StartsFromZero_AndThePreviousRecordStays()
    {
        RunSta(() =>
        {
            var window = CreateWindow("Ets");
            States(window)["ets:first"] = new MainWindow.JobState { SchemaVersion = 2, TelemetryId = "first", CargoWasLoaded = true, DrivenKm = 420, LastTotalKm = 900 };
            Set(window, "_lastJobIdEts", "first");
            Set(window, "_awaitingTelemetryJob", false);
            Invoke(window, "LoadOrInitJobState", "first", false);
            Assert.Equal(420, (double)Get(window, "_jobDrivenKm"));

            // The game now shows another order (other profile, or the next job).
            Invoke(window, "ResetRuntimeJobCounters");
            Set(window, "_lastJobIdEts", "second");
            Invoke(window, "LoadOrInitJobState", "second", true);

            Assert.Equal(0, (double)Get(window, "_jobDrivenKm"));
            Assert.False((bool)Get(window, "_cargoWasLoaded"));
            Assert.False(States(window)["ets:second"].HasProgress);
            Assert.Equal(420, States(window)["ets:first"].DrivenKm);

            // Back to the first one: its own progress, not the second's.
            Invoke(window, "ResetRuntimeJobCounters");
            Set(window, "_lastJobIdEts", "first");
            Invoke(window, "LoadOrInitJobState", "first", true);
            Assert.Equal(420, (double)Get(window, "_jobDrivenKm"));
        });
    }

    [Fact]
    public void IdsOfTheSameDelivery_AreLinkedToOneRecord_Idempotently()
    {
        RunSta(() =>
        {
            var window = CreateWindow("Ets");
            var order = DeliveryFingerprint.Create("berlin", "paris", "tradeaux", "lkwlog", "apples", 5000, "freight_market");
            States(window)["ets:" + order.ToKey()] = new MainWindow.JobState { SchemaVersion = 2, TelemetryId = order.ToKey(), CargoWasLoaded = true, DrivenKm = 50 };
            Set(window, "_lastJobIdEts", order.ToKey());
            Set(window, "_awaitingTelemetryJob", false);
            Invoke(window, "LoadOrInitJobState", order.ToKey(), false);

            for (int i = 0; i < 3; i++)
                Invoke(window, "LinkCurrentIdentity", order.ToKey(), "1778553643", "Berlin_Paris_1050", order);

            var record = Assert.Single(States(window)).Value;
            Assert.Equal(order.ToKey(), record.TelemetryId);                 // the key did not move
            Assert.Equal(new[] { "1778553643" }, record.TrucksBookIds);     // first confirmed id, added once
            Assert.True(record.Fingerprint!.Matches(order));
            Assert.Equal(50, record.DrivenKm);

            // An id of another order is never attached to this record.
            var other = DeliveryFingerprint.Create("paris", "lyon", "a", "b", "steel", 7000, "freight_market");
            Invoke(window, "LinkCurrentIdentity", order.ToKey(), "999", "Paris_Lyon_460", other);
            // Neither is a second TrucksBook id of an order that looks the same.
            Invoke(window, "LinkCurrentIdentity", order.ToKey(), "222", "Berlin_Paris_1050", order);
            // And an id the matching rejected arrives here as "" and links nothing.
            Invoke(window, "LinkCurrentIdentity", order.ToKey(), "", "Berlin_Paris_1050", order);
            var after = States(window)["ets:" + order.ToKey()];
            Assert.Equal(new[] { "1778553643" }, after.TrucksBookIds);
            Assert.False(DeliveryIdentityResolver.HasId(after, "999"));
            Assert.False(DeliveryIdentityResolver.HasId(after, "222"));
        });
    }

    // ---------- cancellation ----------

    private MainWindow WindowWithTrackedDelivery(out DeliveryFingerprint order)
    {
        var window = CreateWindow("Ets");
        order = DeliveryFingerprint.Create("berlin", "paris", "tradeaux", "lkwlog", "apples", 5000, "freight_market");
        States(window)["ets:job"] = new MainWindow.JobState
        {
            SchemaVersion = 2, TelemetryId = "job", CargoWasLoaded = true, DrivenKm = 420, LastTotalKm = 900,
            TrucksBookIds = new List<string> { "1778553643" }, Fingerprint = order
        };
        Set(window, "_lastJobIdEts", "job");
        Set(window, "_awaitingTelemetryJob", false);
        Invoke(window, "LoadOrInitJobState", "job", false);
        File.WriteAllText(Path.Combine(GameFolder("Ets"), "job_job.json"), "{}");
        Set(window, "_sessionJobConfirmed", true);
        return window;
    }

    private static readonly DeliveryMatch NoJobShown = new() { Kind = DeliveryMatchKind.Ambiguous };
    private static DeliveryMatch Shown(string key) => new() { Kind = DeliveryMatchKind.Existing, Key = key };
    private static DeliveryMatch AnotherOrderShown => new() { Kind = DeliveryMatchKind.New, Key = "fp_other" };

    /// <summary>Feeds two seconds of continuous telemetry to an open review.</summary>
    private static void Readings(MainWindow window, bool onJob, DeliveryMatch identity)
    {
        long t = Environment.TickCount64;
        for (int i = 1; i <= 20; i++) Invoke(window, "ReviewCancelEvent", t + i * 100L, onJob, identity);
    }

    private void AssertDeliveryKept(MainWindow window)
    {
        Assert.Equal(420, States(window)["ets:job"].DrivenKm);
        Assert.Equal(420, (double)Get(window, "_jobDrivenKm"));
        Assert.True(File.Exists(Path.Combine(GameFolder("Ets"), "job_job.json")));
        Assert.Empty((HashSet<string>)Get(window, "_cancelledJobs"));
    }

    [Fact]
    public void CancelEvent_WhenNothingIsConfirmedInThisSession_IsDropped()
    {
        RunSta(() =>
        {
            var window = WindowWithTrackedDelivery(out _);
            Set(window, "_sessionJobConfirmed", false);

            Invoke(window, "OpenCancelReview", "telemetry.JobCancelled event");

            Assert.False(((CancelEventReview)Get(window, "_cancelReview")).IsOpen);
            AssertDeliveryKept(window);
        });
    }

    [Fact]
    public void CancelDuringRollback_SaveLoadSeenAfterTheEvent_KeepsTheSnapshot()
    {
        RunSta(() =>
        {
            var window = WindowWithTrackedDelivery(out _);

            // The event arrives first; nothing is applied yet.
            Invoke(window, "OpenCancelReview", "telemetry.JobCancelled event");
            Assert.True(((CancelEventReview)Get(window, "_cancelReview")).IsOpen);
            AssertDeliveryKept(window);

            // The first reading after loading shows the odometer went back. That is noted before
            // the event is looked at, and the earlier save shows no job at all.
            Invoke(window, "NoteDiscontinuity", "odometer-went-back", true);
            Readings(window, onJob: false, NoJobShown);

            Assert.False(((CancelEventReview)Get(window, "_cancelReview")).IsOpen);
            AssertDeliveryKept(window);
        });
    }

    [Fact]
    public void CancelRightAfterATelemetryBreak_KeepsTheSnapshot()
    {
        RunSta(() =>
        {
            var window = WindowWithTrackedDelivery(out _);

            Invoke(window, "NoteDiscontinuity", "telemetry-gap", true);
            Invoke(window, "OpenCancelReview", "telemetry.JobCancelled event");
            Readings(window, onJob: false, NoJobShown);

            AssertDeliveryKept(window);
        });
    }

    [Fact]
    public void LateCancelOfThePreviousOrder_DoesNotTouchTheDeliveryThatIsStillActive()
    {
        RunSta(() =>
        {
            var window = WindowWithTrackedDelivery(out _);

            Invoke(window, "OpenCancelReview", "telemetry.JobCancelled event");
            Readings(window, onJob: true, Shown("job"));

            Assert.False(((CancelEventReview)Get(window, "_cancelReview")).IsOpen);
            AssertDeliveryKept(window);
        });
    }

    [Fact]
    public void CancelWhileItIsUnclearWhichOrderTheGameShows_Waits()
    {
        RunSta(() =>
        {
            var window = WindowWithTrackedDelivery(out _);

            Invoke(window, "OpenCancelReview", "telemetry.JobCancelled event");
            Readings(window, onJob: true, NoJobShown);          // job flag on, order attributes incomplete

            Assert.True(((CancelEventReview)Get(window, "_cancelReview")).IsOpen);
            AssertDeliveryKept(window);

            // The telemetry session ends before it becomes clear: the event is dropped, the snapshot stays.
            Invoke(window, "ResetDeliverySessionTracking");
            Assert.False(((CancelEventReview)Get(window, "_cancelReview")).IsOpen);
            Assert.Equal(420, States(window)["ets:job"].DrivenKm);
        });
    }

    [Theory]
    [InlineData(false)]   // the game shows no job any more
    [InlineData(true)]    // the game already shows another order
    public void RealCancelOfTheTrackedDelivery_EndsTrackingWithoutRestoring(bool anotherOrderTaken)
    {
        RunSta(() =>
        {
            var window = WindowWithTrackedDelivery(out var order);

            Invoke(window, "OpenCancelReview", "telemetry.JobCancelled event");
            AssertDeliveryKept(window);                         // not applied on arrival
            Readings(window, onJob: anotherOrderTaken, anotherOrderTaken ? AnotherOrderShown : NoJobShown);

            Assert.Empty(States(window));
            Assert.Equal(0, (double)Get(window, "_jobDrivenKm"));
            Assert.False((bool)Get(window, "_tripTrackingActive"));
            Assert.False(File.Exists(Path.Combine(GameFolder("Ets"), "job_job.json")));
            var cancelled = (HashSet<string>)Get(window, "_cancelledJobs");
            Assert.Contains("job", cancelled);
            Assert.Contains(order.ToKey(), cancelled);
            Assert.Empty(Directory.Exists(Path.Combine(_root, "logbook")) ? Directory.GetFiles(Path.Combine(_root, "logbook")) : Array.Empty<string>());
        });
    }

    // ---------- logbook ----------

    private MainWindow WindowWithDeliveryReadyToHandIn()
    {
        var window = WindowWithTrackedDelivery(out _);
        Set(window, "_tripTrackingActive", true);
        Set(window, "_tripOrigin", "Berlin");
        Set(window, "_tripDestination", "Paris");
        Set(window, "_tripCargoName", "Apples");
        Set(window, "_tripPlayMode", "Singleplayer");
        Set(window, "_tripTruckBrand", "Scania");
        Set(window, "_tripTruckName", "S");
        Set(window, "_tripStartTimeUtc", DateTime.UtcNow.AddHours(-2));
        return window;
    }

    private string[] LogbookFiles(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : Array.Empty<string>();

    private static List<MainWindow.JobState> PendingTrips(MainWindow window)
    {
        var list = new List<MainWindow.JobState>();
        foreach (var state in States(window).Values) if (state.PendingTrip != null) list.Add(state);
        return list;
    }

    [Fact]
    public void Logbook_ReportsSavedDuplicateAndFailed()
    {
        string folder = Path.Combine(_root, "logbook-direct");
        var logbook = new TripLogbookService(folder);
        var trip = new TripRecord { Origin = "Berlin", Destination = "Paris", DistanceKm = 420, EndTimeUtc = DateTime.UtcNow };

        Assert.Equal(TripSaveResult.Saved, logbook.SaveTrip(trip));
        Assert.Equal(TripSaveResult.Duplicate, logbook.SaveTrip(trip));                    // the same trip again
        var twin = new TripRecord { Origin = "Berlin", Destination = "Paris", DistanceKm = 420.3f, EndTimeUtc = trip.EndTimeUtc.AddSeconds(20) };
        Assert.Equal(TripSaveResult.Duplicate, logbook.SaveTrip(twin));                    // the same delivery reported twice
        Assert.Single(LogbookFiles(folder));

        // A folder that cannot exist (a file is in its place): the write fails and says so.
        string blocked = Path.Combine(_root, "blocked");
        File.WriteAllText(blocked, "not a folder");
        Assert.Equal(TripSaveResult.Failed, new TripLogbookService(blocked).SaveTrip(new TripRecord { Origin = "A", Destination = "B" }));
    }

    [Fact]
    public void Delivered_TripSaved_SnapshotIsRemovedOnlyThen_AndRepeatedEventAddsNothing()
    {
        RunSta(() =>
        {
            var window = WindowWithDeliveryReadyToHandIn();
            string logbook = Path.Combine(_root, "logbook");

            Invoke(window, "ProcessJobDelivered");

            var trip = System.Text.Json.JsonSerializer.Deserialize<TripRecord>(File.ReadAllText(Assert.Single(LogbookFiles(logbook))))!;
            Assert.Equal(420, trip.DistanceKm, 1);
            Assert.Equal("Berlin", trip.Origin);
            Assert.Empty(States(window));                                  // saved: record and snapshot gone
            Assert.Empty(Directory.GetFiles(GameFolder("Ets"), "job_*.json"));
            Assert.Equal(0, (double)Get(window, "_jobDrivenKm"));
            Assert.Contains("[LOGBOOK] Trip saved", File.ReadAllText(Path.Combine(_root, "test.log")));

            // The delivered event comes again (event + shared-memory flag, or a late repeat).
            Invoke(window, "ProcessJobDelivered");
            Invoke(window, "ProcessJobDelivered");
            Invoke(window, "RetryPendingTripSaves");

            Assert.Single(LogbookFiles(logbook));
        });
    }

    [Fact]
    public void Delivered_LogbookWriteFails_SnapshotIsKept_AndTheRetrySavesOneTrip()
    {
        RunSta(() =>
        {
            var window = WindowWithDeliveryReadyToHandIn();
            string blocked = Path.Combine(_root, "blocked-logbook");
            File.WriteAllText(blocked, "not a folder");
            window._tripLogbookOverride = new TripLogbookService(blocked);

            Invoke(window, "ProcessJobDelivered");

            // Not saved: no success in the log, the delivery is kept as a snapshot with the trip.
            Assert.DoesNotContain("[LOGBOOK] Trip saved", File.ReadAllText(Path.Combine(_root, "test.log")));
            var snapshot = Assert.Single(PendingTrips(window));
            Assert.Equal(420, snapshot.PendingTrip!.DistanceKm, 1);
            Assert.Equal(420, snapshot.DrivenKm);
            string snapshotFile = Assert.Single(Directory.GetFiles(GameFolder("Ets"), "job_delivered_*.json"));
            Assert.False(File.Exists(Path.Combine(GameFolder("Ets"), "job_job.json")));   // no longer an active delivery
            Assert.Equal(0, (double)Get(window, "_jobDrivenKm"));

            // Still failing: repeated event and retries change nothing and lose nothing.
            Invoke(window, "ProcessJobDelivered");
            Invoke(window, "RetryPendingTripSaves");
            Assert.Single(PendingTrips(window));
            Assert.True(File.Exists(snapshotFile));

            // The widget restarts; the snapshot comes back from disk and the logbook works again.
            var restarted = CreateWindow("Ets");
            LoadGame(restarted, "Ets", GameFolder("Ets"));
            Assert.Single(PendingTrips(restarted));
            // A finished delivery is never offered for continuation.
            Assert.Empty((IEnumerable<IDeliveryRecord>)typeof(MainWindow).GetMethod("CurrentGameJobRecords", Any)!.Invoke(restarted, null)!);

            string logbook = Path.Combine(_root, "logbook");
            Invoke(restarted, "RetryPendingTripSaves");
            Invoke(restarted, "RetryPendingTripSaves");

            Assert.Equal(420, System.Text.Json.JsonSerializer.Deserialize<TripRecord>(File.ReadAllText(Assert.Single(LogbookFiles(logbook))))!.DistanceKm, 1);
            Assert.Empty(States(restarted));
            Assert.False(File.Exists(snapshotFile));
            Assert.Contains("[LOGBOOK] Trip saved", File.ReadAllText(Path.Combine(_root, "test.log")));
        });
    }

    [Fact]
    public void ApplyRollback_MidTripAndAtPickup_KeepsDistanceAndMaxSpeed()
    {
        RunSta(() =>
        {
            var window = WindowWithDeliveryReadyToHandIn();
            var ledger = new OdometerLedger { LoadOdometerKm = 70000.0 };
            ledger.Add(70000.0, 70002.0, "volvo|TSW001");
            ledger.Add(70002.0, 70003.5, "volvo|TSW001");
            States(window)["ets:job"].Odometer = ledger.Copy();
            Set(window, "_kmLedgerRecordId", "");
            Invoke(window, "EnsureLedgerForCurrentRecord");
            Set(window, "maxSpeedKmh", 92);

            // Mid-trip save loaded (70002.0 km): the 3.5 km stay, HadRollback = true.
            var boundLedger = (OdometerLedger)Get(window, "_kmLedger");
            for (int i = 0; i < OdometerLedger.RollbackConfirmReadings; i++) boundLedger.Observe(70002.0, "volvo|TSW001");
            Invoke(window, "ApplyRollback", 70002.0);

            Assert.Equal(3.5, (double)Get(window, "_jobDrivenKm"), 3);
            Assert.True((bool)Get(window, "_cargoWasLoaded"));
            Assert.True((bool)Get(window, "_deliveryRolledBack"));
            Assert.True(States(window)["ets:job"].HadRollback);
            Assert.Equal(3.5, States(window)["ets:job"].DrivenKm, 3);
            Assert.Equal(92, (int)Get(window, "maxSpeedKmh"));

            // Save from the moment the cargo was taken (70000.0 km): nothing is reset either.
            for (int i = 0; i < OdometerLedger.RollbackConfirmReadings; i++) boundLedger.Observe(70000.0, "volvo|TSW001");
            Invoke(window, "ApplyRollback", 70000.0);

            Assert.Equal(3.5, (double)Get(window, "_jobDrivenKm"), 3);
            Assert.True((bool)Get(window, "_cargoWasLoaded"));
            Assert.True(States(window)["ets:job"].CargoWasLoaded);
            Assert.Equal(3.5, States(window)["ets:job"].DrivenKm, 3);
            Assert.Equal(92, (int)Get(window, "maxSpeedKmh"));
        });
    }
}
