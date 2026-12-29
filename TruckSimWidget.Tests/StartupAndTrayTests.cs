using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ETSOverlay;
using TruckSimWidgetSetup.InstallerCore;
using Xunit;

namespace TruckSimWidget.Tests;

// Launch reason, start at sign-in, automatic show/hide with the game, the licence right
// and the installer side of the startup entry.
public sealed class StartupAndTrayTests
{
    private const string Exe = @"C:\Users\driver\AppData\Local\Programs\TruckSim Widget\TruckSim Widget.exe";

    private sealed class FakeRegistry : IStartupRegistry
    {
        public string? Run;
        public byte[]? Approved;
        public bool Policy;
        public bool FailWrites;
        public int Writes;

        public string? GetRunCommand(string valueName) => Run;
        public void SetRunCommand(string valueName, string command)
        {
            if (FailWrites) throw new UnauthorizedAccessException("denied");
            Run = command;
            Writes++;
        }
        public void DeleteRunCommand(string valueName) => Run = null;
        public byte[]? GetStartupApproved(string valueName) => Approved;
        public void DeleteStartupApproved(string valueName) => Approved = null;
        public bool IsRunListBlockedByPolicy() => Policy;
    }

    private static TraySettings Settings(bool autostart = true, bool tray = true, bool show = true, bool hide = true) => new()
    {
        AutostartEnabled = autostart,
        StartInTray = tray,
        ShowOnGameStart = show,
        HideOnGameExit = hide
    };

    // ---------- launch reason ----------

    [Theory]
    [InlineData(new string[0], "Manual")]
    [InlineData(new[] { "--autostart" }, "Autostart")]
    [InlineData(new[] { "--AUTOSTART" }, "Autostart")]
    [InlineData(new[] { "--updated" }, "Updated")]
    [InlineData(new[] { "--autostart", "--updated" }, "Updated")]
    [InlineData(new[] { "--something" }, "Manual")]
    public void LaunchReason_IsReadFromArguments(string[] args, string expected)
    {
        Assert.Equal(expected, LaunchContext.Parse(args).ToString());
    }

    [Fact]
    public void OnlyAutostartWithBothSettingsAndATrayIcon_StartsHidden()
    {
        Assert.True(TrayAutomationPolicy.ShouldStartHidden(LaunchReason.Autostart, Settings(), trayAvailable: true));

        Assert.False(TrayAutomationPolicy.ShouldStartHidden(LaunchReason.Manual, Settings(), true));
        Assert.False(TrayAutomationPolicy.ShouldStartHidden(LaunchReason.Updated, Settings(), true));
        Assert.False(TrayAutomationPolicy.ShouldStartHidden(LaunchReason.Autostart, Settings(tray: false), true));
        Assert.False(TrayAutomationPolicy.ShouldStartHidden(LaunchReason.Autostart, Settings(autostart: false), true));
        // No icon: the window is shown so the application stays reachable.
        Assert.False(TrayAutomationPolicy.ShouldStartHidden(LaunchReason.Autostart, Settings(), trayAvailable: false));
    }

    // ---------- startup entry ----------

    [Fact]
    public void Command_IsQuotedAbsolutePathWithAutostartArgument()
    {
        Assert.True(StartupRegistration.TryBuildCommand(Exe, out string command, out _));
        Assert.Equal($"\"{Exe}\" --autostart", command);
        Assert.Equal(Exe, StartupRegistration.ExtractExecutablePath(command));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"TruckSim Widget.exe")]                 // not absolute
    [InlineData(@"C:\Apps\Truck""Sim\TruckSim Widget.exe")] // quote inside
    [InlineData(@"C:\Apps\TruckSim Widget.dll")]
    public void InvalidPath_GivesNoCommand(string path)
    {
        Assert.False(StartupRegistration.TryBuildCommand(path, out string command, out string error));
        Assert.Equal("", command);
        Assert.NotEqual("", error);
    }

    [Fact]
    public void TooLongCommand_IsRejectedBeforeWriting()
    {
        var registry = new FakeRegistry();
        string longExe = @"C:\" + new string('a', 260) + @"\TruckSim Widget.exe";

        var status = StartupRegistration.Enable(registry, longExe);

        Assert.Null(registry.Run);
        Assert.NotEqual("", status.Error);
        Assert.False(status.WillRunAtSignIn);
    }

    [Fact]
    public void FirstRun_CreatesTheEntryOnce_LaterStartsDoNotPutARemovedEntryBack()
    {
        var registry = new FakeRegistry();

        var first = StartupRegistration.Reconcile(registry, Exe, wanted: true, createIfMissing: true);
        Assert.True(first.WillRunAtSignIn);
        Assert.Equal(1, registry.Writes);

        // Repeating the migration changes nothing.
        StartupRegistration.Reconcile(registry, Exe, wanted: true, createIfMissing: true);
        Assert.Equal(1, registry.Writes);

        // The user removed the entry outside the application: a normal start leaves it removed.
        registry.Run = null;
        var later = StartupRegistration.Reconcile(registry, Exe, wanted: true, createIfMissing: false);
        Assert.Equal(StartupEntryState.Missing, later.State);
        Assert.Null(registry.Run);
    }

    [Fact]
    public void ExplicitOff_RemovesALeftoverEntry()
    {
        var registry = new FakeRegistry { Run = $"\"{Exe}\" --autostart", Approved = new byte[] { 2, 0, 0 } };

        var status = StartupRegistration.Reconcile(registry, Exe, wanted: false, createIfMissing: true);

        Assert.Equal(StartupEntryState.Missing, status.State);
        Assert.Null(registry.Run);
        Assert.Null(registry.Approved);
    }

    [Fact]
    public void ChangedInstallPath_UpdatesTheEntry_AndKeepsWindowsDisabledState()
    {
        var disabledInWindows = new byte[] { 3, 0, 0, 0 };
        var registry = new FakeRegistry { Run = "\"C:\\Old\\TruckSim Widget.exe\" --autostart", Approved = disabledInWindows };

        // The old file is gone: the install path changed.
        var status = StartupRegistration.Reconcile(registry, Exe, wanted: true, createIfMissing: false, fileExists: _ => false);

        Assert.Equal($"\"{Exe}\" --autostart", registry.Run);
        Assert.Same(disabledInWindows, registry.Approved);                 // not touched
        Assert.Equal(StartupEntryState.DisabledByWindows, status.State);  // the real state is reported
        Assert.False(status.WillRunAtSignIn);
    }

    [Fact]
    public void StartingAnotherCopy_DoesNotTakeOverTheEntryOfTheInstalledWidget()
    {
        // The entry starts the installed widget; a development build (or any second copy) is started.
        string installedCommand = $"\"{Exe}\" --autostart";
        string debugExe = @"C:\Dev\TruckSim-Widget\bin\Debug\net8.0-windows\TruckSim Widget.exe";
        var registry = new FakeRegistry { Run = installedCommand };

        var status = StartupRegistration.Reconcile(registry, debugExe, wanted: true, createIfMissing: true,
            fileExists: path => path == Exe);

        Assert.Equal(installedCommand, registry.Run);
        Assert.Equal(0, registry.Writes);
        Assert.Equal(StartupEntryState.Enabled, status.State);
        Assert.False(status.PointsToThisExecutable);   // reported honestly, nothing rewritten

        // Reading the state (what a Debug start does) writes nothing either.
        StartupRegistration.GetStatus(registry, debugExe);
        Assert.Equal(installedCommand, registry.Run);
        Assert.Equal(0, registry.Writes);

        // Only the explicit switch in the settings moves the entry.
        StartupRegistration.Enable(registry, debugExe);
        Assert.Equal($"\"{debugExe}\" --autostart", registry.Run);
    }

    [Fact]
    public void WindowsAndPolicyStates_AreReported()
    {
        var registry = new FakeRegistry { Run = $"\"{Exe}\" --autostart" };
        Assert.Equal(StartupEntryState.Enabled, StartupRegistration.GetStatus(registry, Exe).State);

        registry.Approved = new byte[] { 2, 0 };
        Assert.Equal(StartupEntryState.Enabled, StartupRegistration.GetStatus(registry, Exe).State);
        registry.Approved = new byte[] { 7, 0 };
        Assert.Equal(StartupEntryState.DisabledByWindows, StartupRegistration.GetStatus(registry, Exe).State);

        registry.Policy = true;
        Assert.Equal(StartupEntryState.BlockedByPolicy, StartupRegistration.GetStatus(registry, Exe).State);
    }

    [Fact]
    public void FailedRegistration_ReportsTheErrorAndTheRealState()
    {
        var registry = new FakeRegistry { FailWrites = true };

        var status = StartupRegistration.Enable(registry, Exe);

        Assert.Equal(StartupEntryState.Missing, status.State);
        Assert.NotEqual("", status.Error);

        registry.FailWrites = false;                                       // the user tries again
        Assert.True(StartupRegistration.Enable(registry, Exe).WillRunAtSignIn);
    }

    // ---------- automatic show / hide ----------

    [Fact]
    public void GameStartsAndCloses_ShowsThenHides()
    {
        var policy = new TrayAutomationPolicy();
        var s = Settings();

        Assert.Equal(TrayAction.None, policy.OnProcessCheck(false, s, entitled: true, hiddenInTray: true));
        Assert.Equal(TrayAction.Show, policy.OnProcessCheck(true, s, true, hiddenInTray: true));
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(true, s, true, hiddenInTray: false));
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(false, s, true, false));   // first miss: not yet closed
        Assert.Equal(TrayAction.Hide, policy.OnProcessCheck(false, s, true, false));   // confirmed
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(false, s, true, true));
    }

    [Fact]
    public void GameAlreadyRunningAtWidgetStart_ShowsOnce()
    {
        var policy = new TrayAutomationPolicy();

        Assert.Equal(TrayAction.Show, policy.OnProcessCheck(true, Settings(), true, hiddenInTray: true));
        // The user hides it by hand; the same state checked again does not show it.
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(true, Settings(), true, hiddenInTray: true));
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(true, Settings(), true, hiddenInTray: true));
    }

    [Fact]
    public void ManualAction_StaysUntilTheNextRealChange()
    {
        var policy = new TrayAutomationPolicy();
        var s = Settings();
        policy.OnProcessCheck(false, s, true, true);
        Assert.Equal(TrayAction.Show, policy.OnProcessCheck(true, s, true, true));

        // Hidden by hand while the game runs: many checks and licence refreshes later still hidden.
        for (int i = 0; i < 20; i++) Assert.Equal(TrayAction.None, policy.OnProcessCheck(true, s, true, hiddenInTray: true));

        // Games closed while it is already hidden: nothing to do. Next start shows it again.
        policy.OnProcessCheck(false, s, true, true);
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(false, s, true, true));
        Assert.Equal(TrayAction.Show, policy.OnProcessCheck(true, s, true, true));
    }

    [Fact]
    public void SwitchingFromEts2ToAts_WithOverlapOrOneMissedCheck_DoesNotFlicker()
    {
        var policy = new TrayAutomationPolicy();
        var s = Settings();
        policy.OnProcessCheck(true, s, true, false);

        // Either process is running the whole time; one check misses both.
        var actions = new[] { true, true, false, true, true }.Select(running => policy.OnProcessCheck(running, s, true, false));

        Assert.All(actions, a => Assert.Equal(TrayAction.None, a));
    }

    [Fact]
    public void OptionsWorkSeparately()
    {
        var showOnly = new TrayAutomationPolicy();
        var s1 = Settings(hide: false);
        showOnly.OnProcessCheck(false, s1, true, true);
        Assert.Equal(TrayAction.Show, showOnly.OnProcessCheck(true, s1, true, true));
        showOnly.OnProcessCheck(false, s1, true, false);
        Assert.Equal(TrayAction.None, showOnly.OnProcessCheck(false, s1, true, false));

        var hideOnly = new TrayAutomationPolicy();
        var s2 = Settings(show: false);
        hideOnly.OnProcessCheck(false, s2, true, true);
        Assert.Equal(TrayAction.None, hideOnly.OnProcessCheck(true, s2, true, true));
        hideOnly.OnProcessCheck(false, s2, true, false);
        Assert.Equal(TrayAction.Hide, hideOnly.OnProcessCheck(false, s2, true, false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void GameAutomation_IsIndependentOfWindowsStartup(bool autostart, bool tray)
    {
        var policy = new TrayAutomationPolicy();
        var settings = Settings(autostart: autostart, tray: tray);
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(false, settings, true, true));
        Assert.Equal(TrayAction.Show, policy.OnProcessCheck(true, settings, true, true));
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(false, settings, true, false));
        Assert.Equal(TrayAction.Hide, policy.OnProcessCheck(false, settings, true, false));
    }

    [Fact]
    public void WithoutRight_NothingHappensAutomatically()
    {
        var policy = new TrayAutomationPolicy();
        var settings = Settings();
        var actions = new[]
        {
            policy.OnProcessCheck(false, settings, false, true),
            policy.OnProcessCheck(true, settings, false, true),
            policy.OnProcessCheck(false, settings, false, false),
            policy.OnProcessCheck(false, settings, false, false)
        };
        Assert.All(actions, action => Assert.Equal(TrayAction.None, action));
    }

    [Fact]
    public void RightLostWhileGameRuns_StopsAutomation_RightRestored_WorksAgain()
    {
        var policy = new TrayAutomationPolicy();
        var s = Settings();
        policy.OnProcessCheck(true, s, true, false);

        // Licence expired: closing the game no longer hides the widget (visibility stays as it is).
        policy.OnProcessCheck(false, s, entitled: false, hiddenInTray: false);
        Assert.Equal(TrayAction.None, policy.OnProcessCheck(false, s, entitled: false, hiddenInTray: false));

        // Right back, saved options still on: the next game start shows the widget.
        Assert.Equal(TrayAction.Show, policy.OnProcessCheck(true, s, entitled: true, hiddenInTray: true));
    }

    // ---------- licence right ----------

    [Fact]
    public void Entitlement_NeedsActiveConfirmedUnexpiredLicenceWithTheFeature()
    {
        var now = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
        var validated = now.AddDays(-3);

        Assert.True(LicenseManager.IsEntitled("active", true, validated, null, true, now));
        Assert.True(LicenseManager.IsEntitled("active", true, validated, now.AddDays(5), true, now));

        Assert.False(LicenseManager.IsEntitled("active", true, validated, now.AddMinutes(-1), true, now)); // expired
        Assert.False(LicenseManager.IsEntitled("inactive", true, validated, null, true, now));
        Assert.False(LicenseManager.IsEntitled("active", false, validated, null, true, now));              // no device token
        Assert.False(LicenseManager.IsEntitled("active", true, DateTime.MinValue, null, true, now));       // never confirmed
        Assert.False(LicenseManager.IsEntitled("active", true, validated, null, hasFeature: false, now));  // plan without the right
    }

    // ---------- saved settings ----------

    [Fact]
    public void StartupSettings_HaveExplicitDefaults_AndAreNeverSynced()
    {
        var state = new MainWindow.AppState();
        Assert.Equal(0, state.StartupSettingsVersion);
        Assert.True(state.AutostartEnabled);
        Assert.False(state.StartInTray);
        Assert.False(state.ShowOnGameStart);
        Assert.False(state.HideOnGameExit);

        var payload = MainWindow.BuildCloudSyncPayload(state).Keys;
        foreach (var name in new[] { "StartupSettingsVersion", "AutostartEnabled", "StartInTray", "ShowOnGameStart", "HideOnGameExit" })
            Assert.DoesNotContain(name, payload);
    }

    [Fact]
    public void LocalStartupChoice_DoesNotChangeTheCloudHash()
    {
        var a = new MainWindow.AppState();
        var b = new MainWindow.AppState { StartupSettingsVersion = 1, AutostartEnabled = false, StartInTray = true, ShowOnGameStart = true, HideOnGameExit = true };

        Assert.Equal(
            MainWindow.ComputeCloudSyncHash(MainWindow.BuildCloudSyncPayload(a)),
            MainWindow.ComputeCloudSyncHash(MainWindow.BuildCloudSyncPayload(b)));
    }

    // ---------- installer ----------

    [Fact]
    public void InstallerAndApplication_UseTheSameEntry()
    {
        Assert.Equal(StartupRegistration.ValueName, AutostartRegistration.ValueName);
        Assert.Equal(LaunchContext.AutostartArgument, AutostartRegistration.AutostartArgument);
        Assert.Equal(StartupRegistration.MaxCommandLength, AutostartRegistration.MaxCommandLength);

        string appDir = Path.GetDirectoryName(Exe)!;
        Assert.True(StartupRegistration.TryBuildCommand(Exe, out string appCommand, out _));
        Assert.Equal(appCommand, AutostartRegistration.BuildCommand(appDir));
    }

    [Fact]
    public void Installer_CleanInstallRegisters_UpdateOnlyRefreshes_OffIsKept()
    {
        string command = AutostartRegistration.BuildCommand(Path.GetDirectoryName(Exe)!)!;
        string oldCommand = "\"C:\\Old\\TruckSim Widget.exe\" --autostart";

        // Clean install.
        Assert.Equal(AutostartRegistration.Change.Write, AutostartRegistration.Decide(null, command, savedChoice: null, cleanInstall: true));
        // Repeated install / interrupted update run again: no duplicate, nothing to do.
        Assert.Equal(AutostartRegistration.Change.None, AutostartRegistration.Decide(command, command, null, true));
        // Update from a version without autostart: the widget applies the default once itself.
        Assert.Equal(AutostartRegistration.Change.None, AutostartRegistration.Decide(null, command, null, cleanInstall: false));
        // Update with the entry removed by the user: not put back.
        Assert.Equal(AutostartRegistration.Change.None, AutostartRegistration.Decide(null, command, true, false));
        // Install path changed: the existing entry follows the file.
        Assert.Equal(AutostartRegistration.Change.Write, AutostartRegistration.Decide(oldCommand, command, true, false));
        // Explicit Off survives update, repair and reinstall.
        Assert.Equal(AutostartRegistration.Change.None, AutostartRegistration.Decide(null, command, false, true));
        Assert.Equal(AutostartRegistration.Change.Remove, AutostartRegistration.Decide(oldCommand, command, false, false));
    }

    // ---------- installer transaction ----------

    private sealed class FakeAutostartRegistry : IAutostartRegistry
    {
        public string? Run;
        public byte[]? Approved;
        public string? GetRunCommand() => Run;
        public void SetRunCommand(string command) => Run = command;
        public void DeleteRunCommand() => Run = null;
        public byte[]? GetStartupApproved() => Approved;
        public void SetStartupApproved(byte[] value) => Approved = value;
        public void DeleteStartupApproved() => Approved = null;
    }

    /// <summary>Runs a step of the installer against a fake registry and a journal in a temporary folder.</summary>
    private static void WithInstallerTransaction(FakeAutostartRegistry registry, string operation, Action<TruckSimWidgetSetup.TransactionEngine.TransactionJournal, string> body)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tsw-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var previous = AutostartRegistration.Registry;
        AutostartRegistration.Registry = registry;
        try
        {
            var journal = TruckSimWidgetSetup.TransactionEngine.TransactionJournal.StartNew(
                operation, "1.6.8", Path.Combine(dir, "journal.json"), Path.Combine(dir, "staging"));
            body(journal, dir);
        }
        finally
        {
            AutostartRegistration.Registry = previous;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private const string OldCommand = "\"C:\\Old\\TruckSim Widget.exe\" --autostart";
    private static readonly string NewDir = Path.GetDirectoryName(Exe)!;
    private static string NewCommand => AutostartRegistration.BuildCommand(NewDir)!;

    [Fact]
    public void InstallerUpdateWithNewPath_ThatFails_RestoresTheOldEntry()
    {
        var disabledInWindows = new byte[] { 3, 0, 0, 0 };
        var registry = new FakeAutostartRegistry { Run = OldCommand, Approved = disabledInWindows };

        WithInstallerTransaction(registry, "Update", (journal, dir) =>
        {
            AutostartRegistration.ApplyDuringInstall(journal, NewDir, cleanInstall: false, Path.Combine(dir, "state.dat"));
            Assert.Equal(NewCommand, registry.Run);                       // follows the new path
            Assert.Same(disabledInWindows, registry.Approved);            // the Windows switch is not touched

            Assert.True(journal.Rollback());                              // a later step failed

            Assert.Equal(OldCommand, registry.Run);                       // back to the old, still valid path
            Assert.Same(disabledInWindows, registry.Approved);
        });
    }

    [Fact]
    public void InstallerUpdate_InterruptedAndRecoveredFromTheJournalFile_RestoresTheOldEntry()
    {
        var registry = new FakeAutostartRegistry { Run = OldCommand };

        WithInstallerTransaction(registry, "Update", (journal, dir) =>
        {
            AutostartRegistration.ApplyDuringInstall(journal, NewDir, cleanInstall: false, Path.Combine(dir, "state.dat"));
            Assert.Equal(NewCommand, registry.Run);

            // The installer process died here. The next run reads the journal from disk.
            var recovered = System.Text.Json.JsonSerializer.Deserialize<TruckSimWidgetSetup.TransactionEngine.TransactionJournal>(
                File.ReadAllText(journal.JournalFilePath), TruckSimWidgetSetup.TransactionEngine.TransactionJournal.JsonOptions)!;
            recovered.JournalFilePath = journal.JournalFilePath;
            recovered.StagingDir = journal.StagingDir;
            Assert.Contains(recovered.Steps, st => st.Operation == AutostartRegistration.StepChange);

            Assert.True(recovered.Rollback());
            Assert.Equal(OldCommand, registry.Run);
        });
    }

    [Fact]
    public void InstallerCleanInstall_ThatFails_LeavesNoEntry_AndSuccessKeepsIt()
    {
        var registry = new FakeAutostartRegistry();

        WithInstallerTransaction(registry, "Install", (journal, dir) =>
        {
            AutostartRegistration.ApplyDuringInstall(journal, NewDir, cleanInstall: true, Path.Combine(dir, "state.dat"));
            Assert.Equal(NewCommand, registry.Run);
            Assert.True(journal.Rollback());
            Assert.Null(registry.Run);                                    // no entry pointing at removed files
        });

        WithInstallerTransaction(registry, "Install", (journal, dir) =>
        {
            AutostartRegistration.ApplyDuringInstall(journal, NewDir, cleanInstall: true, Path.Combine(dir, "state.dat"));
            AutostartRegistration.ApplyDuringInstall(journal, NewDir, cleanInstall: true, Path.Combine(dir, "state.dat"));  // repeated: nothing more
            journal.Commit();
            Assert.Equal(NewCommand, registry.Run);
            Assert.Single(journal.Steps, st => st.Operation == AutostartRegistration.StepChange);
        });
    }

    [Fact]
    public void InstallerUpdate_KeepsExplicitOff_AndRollbackRestoresWhatItRemoved()
    {
        var approved = new byte[] { 2, 0, 0, 0 };
        var registry = new FakeAutostartRegistry { Run = OldCommand, Approved = approved };

        WithInstallerTransaction(registry, "Update", (journal, dir) =>
        {
            string state = Path.Combine(dir, "state.dat");
            File.WriteAllText(state, "{ \"StartupSettingsVersion\": 1, \"AutostartEnabled\": false }");

            AutostartRegistration.ApplyDuringInstall(journal, NewDir, cleanInstall: false, state);
            Assert.Null(registry.Run);                                    // "Off" in the widget wins
            Assert.Null(registry.Approved);

            Assert.True(journal.Rollback());
            Assert.Equal(OldCommand, registry.Run);
            Assert.Equal(approved, registry.Approved);
        });

        // With "Off" and no entry nothing is written at all, on any kind of run.
        var empty = new FakeAutostartRegistry();
        WithInstallerTransaction(empty, "Install", (journal, dir) =>
        {
            string state = Path.Combine(dir, "state.dat");
            File.WriteAllText(state, "{ \"StartupSettingsVersion\": 1, \"AutostartEnabled\": false }");
            AutostartRegistration.ApplyDuringInstall(journal, NewDir, cleanInstall: true, state);
            Assert.Null(empty.Run);
            Assert.Empty(journal.Steps);
        });
    }

    [Fact]
    public void Uninstall_RemovesTheEntry_AndAFailedUninstallPutsItBackWithItsWindowsState()
    {
        var disabledInWindows = new byte[] { 3, 0, 0, 0, 1, 2 };
        var registry = new FakeAutostartRegistry { Run = NewCommand, Approved = disabledInWindows };

        WithInstallerTransaction(registry, "Uninstall", (journal, _) =>
        {
            AutostartRegistration.RemoveDuringUninstall(journal);
            Assert.Null(registry.Run);
            Assert.Null(registry.Approved);

            Assert.True(journal.Rollback());                              // the uninstall failed
            Assert.Equal(NewCommand, registry.Run);
            Assert.Equal(disabledInWindows, registry.Approved);           // still switched off in Windows
        });

        WithInstallerTransaction(registry, "Uninstall", (journal, _) =>
        {
            AutostartRegistration.RemoveDuringUninstall(journal);
            journal.Commit();
            Assert.Null(registry.Run);                                    // gone after a successful uninstall
            Assert.Null(registry.Approved);
        });
    }

    [Fact]
    public void Installer_ReadsTheSavedChoice_OnlyFromAStateThatHasIt()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tsw-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "state.dat");
            Assert.Null(AutostartRegistration.ReadSavedChoice(path));                         // no file

            File.WriteAllText(path, "{ \"UIMode\": \"full\" }");                               // older version
            Assert.Null(AutostartRegistration.ReadSavedChoice(path));

            File.WriteAllText(path, "500|12.5|90|False|10|10");                               // oldest format
            Assert.Null(AutostartRegistration.ReadSavedChoice(path));

            File.WriteAllText(path, "{ \"StartupSettingsVersion\": 1, \"AutostartEnabled\": false }");
            Assert.False(AutostartRegistration.ReadSavedChoice(path));

            File.WriteAllText(path, "{ \"StartupSettingsVersion\": 1, \"AutostartEnabled\": true }");
            Assert.True(AutostartRegistration.ReadSavedChoice(path));

            File.WriteAllText(path, "{ broken");
            Assert.Null(AutostartRegistration.ReadSavedChoice(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
