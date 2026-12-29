using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Controls;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

public class DeliveryResumeRegressionTests
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Theory]
    [InlineData("Ets", "ets:delivery", 123.5f, 104)]
    [InlineData("Ats", "ats:delivery", 76.7f, 85)]
    public void ResetThenSaveThenResume_PreservesSerializedProgress(string game, string key, float distance, int speed)
    {
        RunSta(() =>
        {
            // Bypass application startup, services and user files; exercise the real
            // session reset, save guard and restore methods with a persisted snapshot.
            var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            foreach (var field in typeof(MainWindow).GetFields(Fields))
            {
                if (field.FieldType == typeof(TextBlock)) field.SetValue(window, new TextBlock());
                if (field.FieldType == typeof(Grid)) field.SetValue(window, new Grid());
                if (field.FieldType == typeof(StackPanel)) field.SetValue(window, new StackPanel());
            }
            Set(window, "<ActiveAccentMode>k__BackingField", "standard");
            Set(window, "_currentGame", Enum.Parse(typeof(MainWindow).GetNestedType("GameType", BindingFlags.NonPublic)!, game));
            Set(window, "_deliveryTimer", new DeliveryActiveTimer());
            Set(window, "_tripFines", new List<TripFine>());
            Set(window, "_odo", new OdometerAccumulator());
            Set(window, "_routeTotal", new RouteTotalEstimator());
            Set(window, "_cancelReview", new CancelEventReview());
            Set(window, "_jobEvents", new JobEventTracker());
            Set(window, "_kmLedger", new OdometerLedger());
            Set(window, "_kmLedgerRecordId", "");
            // Keep the test away from the user's saved deliveries.
            window._gameStateRootOverride = System.IO.Path.Combine(AppContext.BaseDirectory, "delivery-resume-test-state");
            Set(window, "appLogFilePath", System.IO.Path.Combine(AppContext.BaseDirectory, "delivery-resume-test.log"));
            var stateType = typeof(MainWindow).GetNestedType("JobState", BindingFlags.NonPublic)!;
            var json = JsonSerializer.Serialize(new
            {
                TelemetryId = "delivery", DrivenDistance = distance, MaxSpeedKmh = speed,
                CargoWasLoaded = true, IsRace = true,
                TripData = new { MaxSpeedKmh = 137f, ActiveDurationTicks = 123456L, TrackingActive = true }
            });
            var saved = JsonSerializer.Deserialize(json, stateType)!;
            var snapshot = JsonSerializer.Serialize(saved, stateType);
            var dictionary = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(string), stateType))!;
            dictionary.Add(key, saved);
            Set(window, "_jobStates", dictionary);
            Set(window, game == "Ats" ? "_lastJobIdAts" : "_lastJobIdEts", "delivery");

            Invoke(window, "ResetCurrentGameSessionState");
            Assert.True((bool)Get(window, "_awaitingTelemetryJob"));
            Invoke(window, "SaveJobState"); // Closing while offline must not replace the snapshot.
            Assert.Same(saved, dictionary[key]);
            Assert.Equal(snapshot, JsonSerializer.Serialize(dictionary[key], stateType));

            Set(window, "_awaitingTelemetryJob", false);
            Invoke(window, "LoadOrInitJobState", "delivery", true);
            // The saved value is in the game's unit (km for ETS2, miles for ATS); the counter is kilometres.
            double expectedKm = game == "Ats" ? distance / 0.621371 : distance;
            Assert.Equal(expectedKm, (double)Get(window, "_jobDrivenKm"), 2);
            Assert.Equal(speed, Get(window, "maxSpeedKmh"));
            Assert.Equal(137f, Get(window, "_tripMaxSpeedKmh"));
            Assert.True((bool)Get(window, "_cargoWasLoaded"));
            Assert.Equal(-1f, Get(window, "_lastTickOdometer"));
            Assert.Equal(123456L, ((DeliveryActiveTimer)Get(window, "_deliveryTimer")).GetTicks());
        });
    }

    [Theory]
    [InlineData("Ets", "ets:job")]
    [InlineData("Ats", "ats:job")]
    public void StoredJobKey_UsesFileGame(string game, string expected)
    {
        var gameType = typeof(MainWindow).GetNestedType("GameType", BindingFlags.NonPublic)!;
        var method = typeof(MainWindow).GetMethod("GetJobStateKey", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal(expected, method.Invoke(null, new[] { Enum.Parse(gameType, game), (object)"job" }));
    }

    private static object Get(object target, string name) => target.GetType().GetField(name, Fields)!.GetValue(target)!;
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, Fields)!.SetValue(target, value);
    private static void Invoke(object target, string name, params object[] args)
    {
        var method = target.GetType().GetMethod(name, Fields)!;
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
    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
