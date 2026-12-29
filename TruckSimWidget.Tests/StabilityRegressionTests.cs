using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using ETSOverlay;
using GameType = ETSOverlay.MainWindow.GameType;
using TruckSimWidgetSetup.FileManager;
using TruckSimWidgetSetup.InstallationState;
using TruckSimWidgetSetup.InstallerCore;
using TruckSimWidgetSetup.UI.ViewModels;
using TruckSimWidgetSetup.TransactionEngine;
using Xunit;

namespace TruckSimWidget.Tests;

public class StabilityRegressionTests
{
    [Theory]
    [InlineData(true, false, true, false, JobEvent.Delivered)]
    [InlineData(false, false, true, false, JobEvent.None)]
    [InlineData(true, true, true, false, JobEvent.None)]
    [InlineData(true, false, false, false, JobEvent.None)]
    [InlineData(true, false, true, true, JobEvent.None)]
    public void ReconnectedDelivery_RequiresConfirmedTransition(bool cargo, bool onJob, bool finished, bool cancel, object expected)
    {
        var events = new JobEventTracker();
        events.Observe(new JobFlags(true, true, false, false, false), 0);
        var pulse = new JobFlags(true, onJob, finished, true, cancel);
        Assert.Equal(expected, events.Observe(pulse, 1800, cargo));
        Assert.Equal(JobEvent.None, events.Observe(pulse, 1900, cargo));
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, true, true)]
    public void PausedClock_StillProcessesSdkChanges(bool updated, bool active, bool online, bool expected) =>
        Assert.Equal(expected, MainWindow.ShouldProcessTelemetry(updated, active, online));

    [Theory]
    [InlineData(true, true, GameType.Ets, GameType.Ets)]
    [InlineData(true, true, GameType.Ats, GameType.Ats)]
    [InlineData(true, false, GameType.Ats, GameType.Ets)]
    [InlineData(false, true, GameType.Ets, GameType.Ats)]
    [InlineData(false, false, GameType.Ats, GameType.Unknown)]
    public void ProcessOverlap_KeepsRunningGame(bool ets, bool ats, object current, object expected) =>
        Assert.Equal(expected, MainWindow.SelectGame(ets, ats, (GameType)current));

    [Fact]
    public void InventoryIsNotAnActiveDelivery()
    {
        var lines = new[] { "Connected to telemetry", "- File (123) is yours", "- File (456) is yours" };
        Assert.Null(TrucksBookLog.Parse(lines, false).DeliveryId);
        var active = TrucksBookLog.Parse(["- Starting delivery 789", ..lines], false);
        Assert.Equal("789", active.DeliveryId);
    }

    [Theory]
    [InlineData("New profile selected")]
    [InlineData("Leave profile")]
    [InlineData("- Cancelled")]
    [InlineData("- Delivered")]
    [InlineData("Exit game (ets)")]
    public void ClosedOrderDoesNotLeakItsId(string boundary)
    {
        var log = TrucksBookLog.Parse(["- Starting delivery 789", "Drive without Client", boundary], false);
        Assert.Null(log.DeliveryId);
        Assert.False(log.KmLost);
        Assert.Equal(boundary == "- Delivered", log.WasDelivered);
    }

    [Fact]
    public void LogRead_RetriesAfterLockAndIgnoresIncompleteIds()
    {
        WithTemporaryFolder(folder =>
        {
            var path = Path.Combine(folder, "log.txt");
            var log = new TrucksBookLog();
            File.WriteAllText(path, "Connected to telemetry\n- Starting delivery 12");
            Assert.Null(log.Read(path, false).DeliveryId);
            File.AppendAllText(path, "3\n");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Throws<IOException>(() => log.Read(path, false));
            Assert.Equal("123", log.Read(path, false).DeliveryId);
            File.Move(path, path + ".old");
            File.WriteAllText(path, "");
            Assert.False(log.Read(path, false).HasSession);
            File.WriteAllLines(path, ["- Delivery exist, continue 321"]);
            Assert.Equal("321", log.Read(path, false).DeliveryId);
        });
    }

    [Fact]
    public void TrucksBook_CachesOnlyTheCurrentGameAndFileRevision()
    {
        WithTemporaryFolder(folder =>
        {
            var path = Path.Combine(folder, "log.txt");
            var log = new TrucksBookLog();
            File.WriteAllLines(path, new[] { "Launched game (ats)", "Leave profile", "- Starting delivery 345",
                "Launched game (ets)", "Connected to telemetry", "- Delivery exist, continue 123" });
            var first = log.Read(path, false);
            Assert.Equal("123", first.DeliveryId);
            Assert.Equal(-1, first.ProfileLeave);
            Assert.Same(first, log.Read(path, false));
            Assert.False(log.Read(path, true).HasSession);
            File.AppendAllLines(path, new[] { "- Delivered", "Disconnected from telemetry", "File is uploaded" });
            var changed = log.Read(path, false);
            Assert.True(changed.WasDelivered);
            Assert.True(changed.Uploaded > changed.Finish);
            Assert.Equal(1, changed.DisconnectsAfterDelivery);
            File.WriteAllText(path, "Launched game (ats)");
            Assert.Null(log.Read(path, true).DeliveryId);
            Assert.False(log.Read(path, false).HasSession);
        });
    }

    [Fact]
    public void EmbeddedInstaller_UsesMatchingWidgetVersion()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        using var payload = new EmbeddedPayloadProvider();
        Assert.Equal(version, payload.Manifest.Version);
        var vm = new InstallerViewModel(new InstallOptions(), new InstallationInfo
            { Status = InstallationStatus.Installed, InstalledVersion = version });
        Assert.True(vm.CanReinstall);
        Assert.False(vm.CanUpdate);
    }

    [Theory]
    [InlineData("1.6.10", "1.6.9", true, false)]
    [InlineData("1.6.10", "1.6.10", false, true)]
    [InlineData("1.6.10", "1.6.10.0", false, true)]
    [InlineData("v1.6.10+build", "1.6.10", false, true)]
    [InlineData("1.6.10", "1.6.11", false, false)]
    [InlineData("1.6.10", "1.6.10-rc.2", true, false)]
    [InlineData("1.6.10", "Unknown", false, false)]
    [InlineData("1.6.13+bad..metadata", "1.6.12", false, false)]
    [InlineData("1.6.13-rc.01", "1.6.12", false, false)]
    [InlineData("1.6.13-rc.10000000000", "1.6.13-rc.9000000000", true, false)]
    [InlineData("1.6.13-rc", "1.6.13-RC", true, false)]
    [InlineData("invalid", "1.6.10", false, false)]
    public void ManageActions_FollowPackageVersion(string package, string installed, bool update, bool reinstall)
    {
        WithTemporaryFolder(folder =>
        {
            new PackageManifest { Version = package }.SaveToFile(Path.Combine(folder, "manifest.json"));
            var vm = new InstallerViewModel(new InstallOptions { CustomSourceDir = folder },
                new InstallationInfo { Status = InstallationStatus.Installed, InstalledVersion = installed });
            Assert.Equal(WizardStep.Manage, vm.CurrentStep);
            Assert.Equal(update, vm.CanUpdate);
            Assert.Equal(reinstall, vm.CanReinstall);
            Exception? failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    var window = new TruckSimWidgetSetup.MainWindow(vm);
                    var panel = (System.Windows.Controls.StackPanel)window.FindName("ManagePanel");
                    var actions = panel.Children.OfType<System.Windows.Controls.StackPanel>().Single();
                    var visible = actions.Children.OfType<System.Windows.Controls.Button>()
                        .Where(b => b.Visibility == System.Windows.Visibility.Visible)
                        .Select(b => b.Content.ToString()).ToArray();
                    window.Close();
                    Assert.Equal(update ? new[] { "Update", "Uninstall" }
                        : reinstall ? new[] { "Reinstall Current Version", "Uninstall" }
                        : new[] { "Uninstall" }, visible);
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        });
    }

    [Theory]
    [InlineData("Ats", "ets", true, "mph", "mi")]
    [InlineData("Ets", "ats", false, "km/h", "km")]
    public void StaleTrucksBookLaunch_PreservesRunningGameUnits(
        string game, string staleGame, bool miles, string speed, string distance)
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var current = typeof(MainWindow).GetField("_currentGame", flags)!;
        current.SetValue(window, Enum.Parse(current.FieldType, game));

        string stale = $"Launched game ({staleGame})";
        Assert.False(TrucksBookLog.Parse(new[] { "Connected", stale, "Leave profile" }, window.UseMiles).HasSession);
        var log = TrucksBookLog.Parse(new[] { stale, "- Starting delivery 123", "Leave profile",
            $"Launched game ({game})", "Connected to telemetry" }, window.UseMiles);
        Assert.True(log.HasSession);
        Assert.Null(log.DeliveryId);
        Assert.Equal(-1, log.ProfileLeave);
        Assert.Equal(4, log.Connected);
        Assert.Equal(miles, window.UseMiles);
        Assert.Equal(speed, typeof(MainWindow).GetMethod("GetSpeedUnitText", flags)!.Invoke(window, null));
        Assert.Equal(distance, typeof(MainWindow).GetMethod("GetDistanceUnitShort", flags)!.Invoke(window, null));
    }

    [Fact]
    public void PendingReplacement_RollbackRestoresOriginalFile()
    {
        WithTemporaryFolder(folder =>
        {
            string target = Path.Combine(folder, "widget.dll");
            string backup = Path.Combine(folder, "original.bak");
            File.WriteAllText(target, "original version");
            File.Copy(target, backup);
            string hash = PackageManifest.ComputeFileSha256(target);
            var journal = TransactionJournal.StartNew("Update", "test",
                Path.Combine(folder, "journal.json"), Path.Combine(folder, "staging"));

            journal.BeginStep("ReplaceFile", "widget.dll", target, backup, hash);
            File.WriteAllText(target, "incomplete replacement");

            Assert.True(journal.Rollback());
            Assert.Equal("original version", File.ReadAllText(target));
        });
    }

    [Fact]
    public void PendingInstall_RollbackRemovesPartialFile()
    {
        WithTemporaryFolder(folder =>
        {
            string target = Path.Combine(folder, "new.dll");
            var journal = TransactionJournal.StartNew("Install", "test",
                Path.Combine(folder, "journal.json"), Path.Combine(folder, "staging"));

            journal.BeginStep("CopyFile", "new.dll", target, "", "");
            File.WriteAllText(target, "partial payload");

            Assert.True(journal.Rollback());
            Assert.False(File.Exists(target));
        });
    }

    [Theory]
    [InlineData("CopyPlugin")]
    [InlineData("SaveStateFile")]
    public void MissingRollbackBackup_PreservesTargetAndReportsFailure(string operation)
    {
        WithTemporaryFolder(folder =>
        {
            string target = Path.Combine(folder, "existing.dat");
            File.WriteAllText(target, "current file");
            var journal = TransactionJournal.StartNew("Update", "test",
                Path.Combine(folder, "journal.json"), Path.Combine(folder, "staging"));

            journal.BeginStep(operation, "", target, Path.Combine(folder, "missing.bak"), "original-hash");

            Assert.False(journal.Rollback());
            Assert.Equal("current file", File.ReadAllText(target));
            Assert.Equal("PENDING", journal.Status);
        });
    }

    [Fact]
    public void UnwritableJournal_StopsBeforeAnyMutation()
    {
        WithTemporaryFolder(folder =>
        {
            string journalPath = Path.Combine(folder, "occupied");
            Directory.CreateDirectory(journalPath);

            Assert.Throws<UnauthorizedAccessException>(() => TransactionJournal.StartNew(
                "Update", "test", journalPath, Path.Combine(folder, "staging")));
        });
    }

    [Fact]
    public void ExistingPendingJournal_CannotBeOverwritten()
    {
        WithTemporaryFolder(folder =>
        {
            string journalPath = Path.Combine(folder, "journal.json");
            var original = TransactionJournal.StartNew("Update", "old", journalPath,
                Path.Combine(folder, "staging"));
            original.BeginStep("CopyFile", "new.dll", Path.Combine(folder, "new.dll"), "", "");
            string recordedJournal = File.ReadAllText(journalPath);

            Assert.Throws<InvalidOperationException>(() => TransactionJournal.StartNew(
                "Update", "new", journalPath, Path.Combine(folder, "staging")));
            Assert.Equal(recordedJournal, File.ReadAllText(journalPath));
        });
    }

    [Fact]
    public void UnwritableAppLog_DoesNotRecurse()
    {
        WithTemporaryFolder(folder =>
        {
            var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            typeof(MainWindow).GetField("appLogFilePath", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, folder); // A directory cannot be opened as the log file.

            window.WriteLog("failure is contained");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrCorruptAggregateState_RecoversJobFile(bool corruptAggregate)
    {
        WithTemporaryFolder(folder =>
        {
            if (corruptAggregate) File.WriteAllText(Path.Combine(folder, "state.json"), "{broken");
            File.WriteAllText(Path.Combine(folder, "job_delivery.json"),
                "{\"TelemetryId\":\"delivery\",\"DrivenDistance\":42.5,\"MaxSpeedKmh\":92,\"CargoWasLoaded\":true}");

            var (window, jobs, gameType) = CreateWindowForJobLoad(folder);
            LoadGameStateFromFolder(window, gameType, folder);

            Assert.Equal("delivery", GetField(window, "_lastJobIdAts"));
            var state = jobs["ats:delivery"]!;
            Assert.Equal(42.5f, state.GetType().GetProperty("DrivenDistance")!.GetValue(state));
            Assert.Equal(92, state.GetType().GetProperty("MaxSpeedKmh")!.GetValue(state));
        });
    }

    [Fact]
    public void JobFileNewerThanAggregate_RecoversLatestProgress()
    {
        WithTemporaryFolder(folder =>
        {
            string aggregatePath = Path.Combine(folder, "state.json");
            string jobPath = Path.Combine(folder, "job_delivery.json");
            File.WriteAllText(aggregatePath,
                "{\"LastJobId\":\"delivery\",\"JobStates\":{\"ats:delivery\":{\"TelemetryId\":\"delivery\",\"DrivenDistance\":5,\"MaxSpeedKmh\":30,\"CargoWasLoaded\":true}}}");
            File.WriteAllText(jobPath,
                "{\"TelemetryId\":\"delivery\",\"DrivenDistance\":50,\"MaxSpeedKmh\":95,\"CargoWasLoaded\":true}");
            File.SetLastWriteTimeUtc(aggregatePath, DateTime.UtcNow.AddMinutes(-2));
            File.SetLastWriteTimeUtc(jobPath, DateTime.UtcNow.AddMinutes(-1));

            var (window, jobs, gameType) = CreateWindowForJobLoad(folder);
            LoadGameStateFromFolder(window, gameType, folder);

            var state = jobs["ats:delivery"]!;
            Assert.Equal(50f, state.GetType().GetProperty("DrivenDistance")!.GetValue(state));
            Assert.Equal(95, state.GetType().GetProperty("MaxSpeedKmh")!.GetValue(state));
        });
    }

    private static (MainWindow Window, IDictionary Jobs, object GameType) CreateWindowForJobLoad(string folder)
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var gameType = typeof(MainWindow).GetNestedType("GameType", BindingFlags.NonPublic)!;
        var stateType = typeof(MainWindow).GetNestedType("JobState", BindingFlags.NonPublic)!;
        var jobs = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(string), stateType))!;
        typeof(MainWindow).GetField("_jobStates", fields)!.SetValue(window, jobs);
        typeof(MainWindow).GetField("appLogFilePath", fields)!.SetValue(window, Path.Combine(folder, "app.log"));
        return (window, jobs, Enum.Parse(gameType, "Ats"));
    }

    private static void LoadGameStateFromFolder(MainWindow window, object gameType, string folder)
    {
        typeof(MainWindow).GetMethod("LoadGameState", BindingFlags.Instance | BindingFlags.NonPublic,
            null, new[] { gameType.GetType(), typeof(string) }, null)!
            .Invoke(window, new[] { gameType, folder });
    }

    private static object? GetField(MainWindow window, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);

    private static void WithTemporaryFolder(Action<string> action)
    {
        string folder = Path.Combine(Path.GetTempPath(), "tsw_stability_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { action(folder); }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
