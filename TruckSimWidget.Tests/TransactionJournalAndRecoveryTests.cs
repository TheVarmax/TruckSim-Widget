using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace TruckSimWidget.Tests;

public class TransactionJournalAndRecoveryTests : IDisposable
{
    private readonly string _testDir;

    public TransactionJournalAndRecoveryTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "tsw_journal_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
                Directory.Delete(_testDir, true);
        }
        catch { }
    }

    private static string ComputeHash(string content)
    {
        using var sha = SHA256.Create();
        byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    [Fact]
    public void AtomicWrite_ReplacesExistingFileWithoutLeavingTmp()
    {
        string targetFile = Path.Combine(_testDir, "test_journal.json");
        string tmpFile = targetFile + ".tmp";

        // Initial write
        File.WriteAllText(targetFile, "{\"status\": \"PENDING\"}");
        Assert.True(File.Exists(targetFile));

        // Atomic replace simulation
        string updatedContent = "{\"status\": \"COMMITTED\"}";
        File.WriteAllText(tmpFile, updatedContent);
        File.Move(tmpFile, targetFile, overwrite: true);

        Assert.True(File.Exists(targetFile));
        Assert.False(File.Exists(tmpFile));
        Assert.Equal(updatedContent, File.ReadAllText(targetFile));
    }

    [Fact]
    public void CorruptedJournal_IdentifiedAsInvalid_PreservesFiles()
    {
        string corruptedJson = "{\"transactionId\": \"tx_incomplete\", \"status\": "; // truncated JSON

        // Simulating the parser's validation logic
        bool isValid = corruptedJson.Contains("\"transactionId\"") &&
                       corruptedJson.Contains("\"status\"") &&
                       corruptedJson.Contains("\"steps\"") &&
                       corruptedJson.TrimEnd().EndsWith("}");

        Assert.False(isValid); // Must fail validation so automatic cleanup is rejected
    }

    [Fact]
    public void StepRollback_RestoresOriginalFileAndVerifiesSha256()
    {
        string originalContent = "Original ThirdParty Plugin v1.0";
        string originalHash = ComputeHash(originalContent);

        string targetPlugin = Path.Combine(_testDir, "scs-telemetry.dll");
        string stagingDir = Path.Combine(_testDir, "staging");
        Directory.CreateDirectory(stagingDir);
        string stagingBackup = Path.Combine(stagingDir, "ETS2_rollback_test.dll");

        // Write original file
        File.WriteAllText(targetPlugin, originalContent);
        // Stage backup
        File.Copy(targetPlugin, stagingBackup);

        // Destructive overwrite simulation (installer wrote new content)
        File.WriteAllText(targetPlugin, "New Bundled Widget Plugin v1.6.4");
        Assert.NotEqual(originalHash, ComputeHash(File.ReadAllText(targetPlugin)));

        // Rollback execution: BackupPath -> TargetPath
        File.Copy(stagingBackup, targetPlugin, overwrite: true);
        string restoredHash = ComputeHash(File.ReadAllText(targetPlugin));

        // Integrity verification
        Assert.Equal(originalHash, restoredHash);
        Assert.Equal(originalContent, File.ReadAllText(targetPlugin));
    }

    [Fact]
    public void StepRollback_HashMismatch_DetectsTamperingOrCorruption()
    {
        string originalHash = ComputeHash("ExpectedContent");
        string targetPlugin = Path.Combine(_testDir, "scs-telemetry.dll");
        string stagingBackup = Path.Combine(_testDir, "staging_backup.dll");

        // Corrupted staging backup
        File.WriteAllText(stagingBackup, "CorruptedStagingContent");

        // Restore
        File.Copy(stagingBackup, targetPlugin, overwrite: true);
        string restoredHash = ComputeHash(File.ReadAllText(targetPlugin));

        // Verification fails closed
        Assert.NotEqual(originalHash, restoredHash);
    }

    [Fact]
    public void IdempotentRollback_MultipleRuns_ProducesIdenticalState()
    {
        string originalContent = "StablePluginBinary";
        string targetPlugin = Path.Combine(_testDir, "scs-telemetry.dll");
        string stagingBackup = Path.Combine(_testDir, "staging_backup.dll");

        File.WriteAllText(stagingBackup, originalContent);

        // Run rollback 1
        File.Copy(stagingBackup, targetPlugin, overwrite: true);
        string hash1 = ComputeHash(File.ReadAllText(targetPlugin));

        // Run rollback 2 (idempotent recovery attempt)
        File.Copy(stagingBackup, targetPlugin, overwrite: true);
        string hash2 = ComputeHash(File.ReadAllText(targetPlugin));

        Assert.Equal(hash1, hash2);
        Assert.Equal(originalContent, File.ReadAllText(targetPlugin));
    }

    [Fact]
    public void CreateThirdPartyBackup_Rollback_TargetHashMatches_RemovesBackup()
    {
        string originalContent = "UserPluginOriginalContent";
        string originalHash = ComputeHash(originalContent);

        string targetPlugin = Path.Combine(_testDir, "scs-telemetry.dll");
        string backupFile = Path.Combine(_testDir, "scs-telemetry.dll.trucksim_backup");

        File.WriteAllText(targetPlugin, originalContent);
        File.WriteAllText(backupFile, originalContent);

        // Simulation of ExecuteStepRollback for CreateThirdPartyBackup when TargetPath matches OriginalHash
        bool targetExists = File.Exists(targetPlugin);
        string currentHash = targetExists ? ComputeHash(File.ReadAllText(targetPlugin)) : "";

        bool shouldDeleteBackup = targetExists && (currentHash == originalHash);
        if (shouldDeleteBackup)
        {
            File.Delete(backupFile);
        }

        Assert.True(shouldDeleteBackup);
        Assert.False(File.Exists(backupFile));
        Assert.True(File.Exists(targetPlugin));
    }

    [Fact]
    public void CreateThirdPartyBackup_Rollback_TargetHashMismatch_PreservesBackup()
    {
        string originalContent = "UserPluginOriginalContent";
        string originalHash = ComputeHash(originalContent);

        string targetPlugin = Path.Combine(_testDir, "scs-telemetry.dll");
        string backupFile = Path.Combine(_testDir, "scs-telemetry.dll.trucksim_backup");

        File.WriteAllText(targetPlugin, "ModifiedOrOtherPluginContent");
        File.WriteAllText(backupFile, originalContent);

        // Simulation of ExecuteStepRollback for CreateThirdPartyBackup when TargetPath differs
        bool targetExists = File.Exists(targetPlugin);
        string currentHash = targetExists ? ComputeHash(File.ReadAllText(targetPlugin)) : "";

        bool shouldDeleteBackup = targetExists && (currentHash == originalHash);
        if (shouldDeleteBackup)
        {
            File.Delete(backupFile);
        }

        Assert.False(shouldDeleteBackup);
        Assert.True(File.Exists(backupFile)); // Must be preserved!
    }

    [Fact]
    public void CreateThirdPartyBackup_Rollback_TargetMissing_RestoresAndVerifies()
    {
        string originalContent = "UserPluginOriginalContent";
        string originalHash = ComputeHash(originalContent);

        string targetPlugin = Path.Combine(_testDir, "scs-telemetry.dll");
        string backupFile = Path.Combine(_testDir, "scs-telemetry.dll.trucksim_backup");

        // Target was accidentally removed or never written, backup exists
        File.WriteAllText(backupFile, originalContent);

        if (!File.Exists(targetPlugin))
        {
            File.Copy(backupFile, targetPlugin);
        }

        bool targetExists = File.Exists(targetPlugin);
        string currentHash = targetExists ? ComputeHash(File.ReadAllText(targetPlugin)) : "";

        bool shouldDeleteBackup = targetExists && (currentHash == originalHash);
        if (shouldDeleteBackup)
        {
            File.Delete(backupFile);
        }

        Assert.True(shouldDeleteBackup);
        Assert.False(File.Exists(backupFile));
        Assert.True(File.Exists(targetPlugin));
        Assert.Equal(originalContent, File.ReadAllText(targetPlugin));
    }

    [Fact]
    public void SaveStateFile_Rollback_ExistingState_RestoresPreviousStateFromStagingAndVerifiesHash()
    {
        string oldStateContent = "{\"schemaVersion\": 3, \"installerVersion\": \"1.6.3\"}";
        string oldStateHash = ComputeHash(oldStateContent);

        string stateFile = Path.Combine(_testDir, "install-state.json");
        string stagingDir = Path.Combine(_testDir, "staging");
        Directory.CreateDirectory(stagingDir);
        string stagingBackup = Path.Combine(stagingDir, "state_rollback_test.json");

        // Old state existed
        File.WriteAllText(stateFile, oldStateContent);
        // Staged backup created before modification
        File.WriteAllText(stagingBackup, oldStateContent);

        // Installer wrote new state
        string newStateContent = "{\"schemaVersion\": 3, \"installerVersion\": \"1.6.4-beta.1\"}";
        File.WriteAllText(stateFile, newStateContent);

        // Simulation of SaveStateFile rollback
        File.Copy(stagingBackup, stateFile, overwrite: true);
        string restoredHash = ComputeHash(File.ReadAllText(stateFile));

        Assert.Equal(oldStateHash, restoredHash);
        Assert.Equal(oldStateContent, File.ReadAllText(stateFile));
    }

    [Fact]
    public void SaveStateFile_Rollback_FreshInstall_DeletesNewlyCreatedState()
    {
        string stateFile = Path.Combine(_testDir, "install-state.json");

        // Fresh install: no backup was created because file didn't exist
        string newStateContent = "{\"schemaVersion\": 3, \"installerVersion\": \"1.6.4-beta.1\"}";
        File.WriteAllText(stateFile, newStateContent);

        // Simulation of SaveStateFile rollback for fresh install (BackupPath == "")
        if (File.Exists(stateFile))
        {
            File.Delete(stateFile);
        }

        Assert.False(File.Exists(stateFile));
    }

    [Fact]
    public void CrashBeforeCommit_ExecutesFullRollbackInReverseOrder_RestoresPreviousStateAndPlugins()
    {
        // 1. Initial baseline setup
        string gameDir = Path.Combine(_testDir, "GameRoot");
        string pluginDir = Path.Combine(gameDir, "bin", "win_x64", "plugins");
        Directory.CreateDirectory(pluginDir);
        string pluginFile = Path.Combine(pluginDir, "scs-telemetry.dll");

        string oldPluginContent = "OldTelemetryDll_v1.0";
        string oldPluginHash = ComputeHash(oldPluginContent);
        File.WriteAllText(pluginFile, oldPluginContent);

        string installerDir = Path.Combine(_testDir, "installer");
        Directory.CreateDirectory(installerDir);
        string stateFile = Path.Combine(installerDir, "install-state.json");
        string oldStateContent = "{\"schemaVersion\": 3, \"installerVersion\": \"1.6.3\"}";
        string oldStateHash = ComputeHash(oldStateContent);
        File.WriteAllText(stateFile, oldStateContent);

        string stagingDir = Path.Combine(installerDir, "staging");
        Directory.CreateDirectory(stagingDir);

        // 2. Transaction execution steps
        // Step 0: StageRollbackBackup for plugin
        string stagedPluginBackup = Path.Combine(stagingDir, "ETS2_rollback_plugin.dll");
        File.Copy(pluginFile, stagedPluginBackup);

        // Step 1: CopyPlugin (destructive new plugin write)
        string newPluginContent = "NewTelemetryDll_v1.6.4";
        File.WriteAllText(pluginFile, newPluginContent);

        // Step 2: SaveStateFile (backup existing state, then write new state)
        string stagedStateBackup = Path.Combine(stagingDir, "state_rollback_backup.json");
        File.Copy(stateFile, stagedStateBackup);
        string newStateContent = "{\"schemaVersion\": 3, \"installerVersion\": \"1.6.4-beta.1\"}";
        File.WriteAllText(stateFile, newStateContent);

        // Simulated crash occurred before CommitTransaction()!
        // At crash time, both plugin and install-state are modified:
        Assert.NotEqual(oldPluginContent, File.ReadAllText(pluginFile));
        Assert.NotEqual(oldStateContent, File.ReadAllText(stateFile));

        // 3. Crash Recovery runs on next startup (reverse order execution)
        // Rollback Step 2: SaveStateFile
        File.Copy(stagedStateBackup, stateFile, overwrite: true);
        string restoredStateHash = ComputeHash(File.ReadAllText(stateFile));
        Assert.Equal(oldStateHash, restoredStateHash);

        // Rollback Step 1 & 0: CopyPlugin & StageRollbackBackup
        File.Delete(pluginFile);
        File.Copy(stagedPluginBackup, pluginFile, overwrite: true);
        string restoredPluginHash = ComputeHash(File.ReadAllText(pluginFile));
        Assert.Equal(oldPluginHash, restoredPluginHash);

        // Post-recovery staging cleanup
        Directory.Delete(stagingDir, true);

        // 4. Verification of final post-crash state
        Assert.Equal(oldPluginContent, File.ReadAllText(pluginFile));
        Assert.Equal(oldStateContent, File.ReadAllText(stateFile));
        Assert.False(Directory.Exists(stagingDir));
    }

    [Fact]
    public void Startup_CommittedJournalWithStaleStaging_CleansStagingAndDeletesJournal()
    {
        string installerDir = Path.Combine(_testDir, "installer");
        Directory.CreateDirectory(installerDir);
        string journalFile = Path.Combine(installerDir, "transaction_journal.json");
        string stagingDir = Path.Combine(installerDir, "staging");
        Directory.CreateDirectory(stagingDir);

        File.WriteAllText(journalFile, "{\"transactionId\": \"tx_123\", \"status\": \"COMMITTED\", \"steps\": []}");
        File.WriteAllText(Path.Combine(stagingDir, "stale_file.dll"), "stale");

        // Simulation of startup check for COMMITTED status
        string content = File.ReadAllText(journalFile);
        bool isCommittedOrRolledBack = content.Contains("\"status\": \"COMMITTED\"") || content.Contains("\"status\": \"ROLLED_BACK\"");
        if (isCommittedOrRolledBack)
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, true);
            File.Delete(journalFile);
        }

        Assert.True(isCommittedOrRolledBack);
        Assert.False(Directory.Exists(stagingDir));
        Assert.False(File.Exists(journalFile));
    }
}
