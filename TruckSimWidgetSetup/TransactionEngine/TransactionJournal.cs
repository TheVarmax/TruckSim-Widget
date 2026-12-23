using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TruckSimWidgetSetup.Common;
using TruckSimWidgetSetup.Diagnostics;
using TruckSimWidgetSetup.FileManager;
using TruckSimWidgetSetup.InstallerCore;
using TruckSimWidgetSetup.PluginManager;

namespace TruckSimWidgetSetup.TransactionEngine;

public class TransactionJournal
{
    private readonly object _lock = new();

    [JsonPropertyName("transactionId")]
    public string TransactionId { get; set; } = string.Empty;

    [JsonPropertyName("operation")]
    public string Operation { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = "PENDING";

    [JsonPropertyName("timestamp")]
    public string Timestamp { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");

    [JsonPropertyName("steps")]
    public List<TransactionStep> Steps { get; set; } = new();

    [JsonIgnore]
    public string JournalFilePath { get; set; } = Constants.GetTransactionJournalFilePath();

    [JsonIgnore]
    public string StagingDir { get; set; } = Constants.GetTransactionStagingDir();

    // Separate from persistent installer staging; absent in pre-I4 journals.
    [JsonPropertyName("pluginStagingDir")]
    public string PluginStagingDir { get; set; } = string.Empty;

    internal string GetPluginStagingDir()
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(PluginStagingDir))
            {
                var staging = PluginStagingDirectory.Create();
                PluginStagingDir = staging.Path;
                try { FlushToDisk(); }
                catch { staging.Dispose(); PluginStagingDir = string.Empty; throw; }
            }
            if (!PluginStagingDirectory.IsOwnedPath(PluginStagingDir))
                throw new IOException("Invalid telemetry plugin staging directory.");
            return PluginStagingDir;
        }
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static TransactionJournal StartNew(string operation, string version, string? journalFilePath = null, string? stagingDir = null)
    {
        var journal = new TransactionJournal
        {
            TransactionId = $"tx_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}",
            Operation = operation,
            Version = version,
            Status = "PENDING",
            Timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss")
        };

        if (!string.IsNullOrEmpty(journalFilePath))
        {
            journal.JournalFilePath = journalFilePath;
        }
        if (!string.IsNullOrEmpty(stagingDir))
        {
            journal.StagingDir = stagingDir;
        }

        if (File.Exists(journal.JournalFilePath))
        {
            throw new InvalidOperationException($"An unresolved transaction journal already exists: {journal.JournalFilePath}");
        }

        journal.FlushToDisk();
        InstallerLogger.LogInfo($"Initialized transaction: {journal.TransactionId} ({operation} v{version})");
        return journal;
    }

    public int BeginStep(string op, string source, string target, string backup, string originalHash,
        DesktopProtocolChange? desktopProtocol = null)
    {
        lock (_lock)
        {
            int idx = Steps.Count;
            var step = new TransactionStep
            {
                StepIndex = idx,
                Operation = op,
                SourcePath = source,
                TargetPath = target,
                BackupPath = backup,
                OriginalHash = originalHash,
                DesktopProtocol = desktopProtocol,
                Status = "STEP_PENDING"
            };

            Steps.Add(step);
            FlushToDisk();
            return idx;
        }
    }

    public void CompleteStep(int stepIndex, string? newHash = null)
    {
        lock (_lock)
        {
            if (stepIndex >= 0 && stepIndex < Steps.Count)
            {
                Steps[stepIndex].Status = "STEP_COMPLETED";
                if (!string.IsNullOrEmpty(newHash))
                {
                    Steps[stepIndex].NewHash = newHash;
                }

                FlushToDisk();
            }
        }
    }

    public void FlushToDisk()
    {
        lock (_lock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(JournalFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(this, JsonOptions);
                string tmpPath = JournalFilePath + ".tmp";

                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, JournalFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                InstallerLogger.LogErr($"Failed to atomically write transaction journal: {ex.Message}");
                // A file mutation must never proceed without a durable rollback record.
                throw;
            }
        }
    }

    public bool Rollback()
        => Rollback(new PluginFileOperations());

    internal bool Rollback(PluginFileOperations pluginFiles)
    {
        lock (_lock)
        {
            InstallerLogger.LogWarn($"Executing transaction rollback for: {TransactionId}");
            bool allSucceeded = true;

            for (int i = Steps.Count - 1; i >= 0; i--)
            {
                var step = Steps[i];
                if (step.Status != "STEP_COMPLETED" &&
                    !(step.Status == "STEP_PENDING" && step.Operation is
                        "CopyFile" or "CopyPlugin" or "ReplaceFile" or "DeleteFile" or
                        "CreateDir" or "SaveStateFile" or "SaveManifestFile" or "CreateThirdPartyBackup" or
                        AutostartRegistration.StepChange or AutostartRegistration.StepRemove or DesktopProtocolRegistration.StepName))
                    continue;

                try
                {
                    if (!ExecuteStepRollback(step, pluginFiles))
                    {
                        allSucceeded = false;
                        InstallerLogger.LogErr($"Rollback failed for step {step.StepIndex} ({step.Operation}): {step.TargetPath}");
                        // Earlier application steps may remove/replace the only
                        // verified helper needed to retry protected plugin restore.
                        if (step.Operation is "CopyPlugin" or "CreateThirdPartyBackup") break;
                    }
                }
                catch (Exception ex)
                {
                    allSucceeded = false;
                    InstallerLogger.LogErr($"Exception rolling back step {step.StepIndex}: {ex.Message}");
                    if (step.Operation is "CopyPlugin" or "CreateThirdPartyBackup") break;
                }
            }

            if (allSucceeded)
            {
                Status = "ROLLED_BACK";
                FlushToDisk();
                InstallerLogger.LogInfo($"Rollback completed successfully for {TransactionId}.");

                // Clean staging directory
                CleanupStagingDir();
            }
            else
            {
                InstallerLogger.LogErr($"Rollback encountered errors for {TransactionId}. Journal left in PENDING for diagnostics.");
            }

            return allSucceeded;
        }
    }

    public void Commit()
    {
        lock (_lock)
        {
            Status = "COMMITTED";
            FlushToDisk();
            InstallerLogger.LogInfo($"Transaction {TransactionId} committed successfully.");

            // Clean staging directory
            CleanupStagingDir();

            // Remove committed journal file
            try
            {
                if (File.Exists(JournalFilePath))
                {
                    File.Delete(JournalFilePath);
                }
            }
            catch { }
        }
    }

    internal void CleanupStagingDir()
    {
        PluginStagingDirectory.Cleanup(PluginStagingDir);
        try
        {
            if (Directory.Exists(StagingDir))
            {
                Directory.Delete(StagingDir, recursive: true);
            }
        }
        catch { }
    }

    internal static bool ExecuteStepRollback(TransactionStep step, PluginFileOperations? pluginFiles = null)
    {
        pluginFiles ??= new PluginFileOperations();
        InstallerLogger.LogInfo($"Rolling back step {step.StepIndex} ({step.Operation}): {step.TargetPath}");

        switch (step.Operation)
        {
            case "CopyFile":
            case "CopyPlugin":
                if (!string.IsNullOrEmpty(step.BackupPath) && !File.Exists(step.BackupPath))
                {
                    InstallerLogger.LogErr($"Rollback backup is missing: {step.BackupPath}");
                    return false;
                }

                if (step.Operation == "CopyPlugin")
                {
                    // Verify the original before any destructive restore. Both new
                    // TEMP backups and legacy LocalAppData journals use this flow.
                    if (!string.IsNullOrEmpty(step.BackupPath))
                        return pluginFiles.RestoreVerified(step.BackupPath, step.TargetPath, step.OriginalHash);
                    try { File.Delete(step.TargetPath); return true; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { return ElevatedHelperRunner.DeletePluginFileElevated(step.TargetPath); }
                }

                // If target was created, delete it
                if (File.Exists(step.TargetPath))
                {
                    File.Delete(step.TargetPath);
                }

                // If a backup existed before this copy, restore it
                if (!string.IsNullOrEmpty(step.BackupPath) && File.Exists(step.BackupPath))
                {
                    File.Copy(step.BackupPath, step.TargetPath, overwrite: true);
                    if (!string.IsNullOrEmpty(step.OriginalHash))
                    {
                        string restoredHash = PackageManifest.ComputeFileSha256(step.TargetPath);
                        if (!string.Equals(restoredHash, step.OriginalHash, StringComparison.OrdinalIgnoreCase))
                        {
                            InstallerLogger.LogErr($"Restored file SHA-256 mismatch! Expected {step.OriginalHash}, got {restoredHash}");
                            return false;
                        }
                    }
                }
                return true;

            case "ReplaceFile":
                // Restore backup -> target
                if (!string.IsNullOrEmpty(step.BackupPath) && File.Exists(step.BackupPath))
                {
                    File.Copy(step.BackupPath, step.TargetPath, overwrite: true);
                    if (!string.IsNullOrEmpty(step.OriginalHash))
                    {
                        string restoredHash = PackageManifest.ComputeFileSha256(step.TargetPath);
                        if (!string.Equals(restoredHash, step.OriginalHash, StringComparison.OrdinalIgnoreCase))
                        {
                            InstallerLogger.LogErr($"Restored file SHA-256 mismatch! Expected {step.OriginalHash}, got {restoredHash}");
                            return false;
                        }
                    }
                    return true;
                }
                return false;

            case "DeleteFile":
                // Restore deleted file from backup
                if (!string.IsNullOrEmpty(step.BackupPath) && File.Exists(step.BackupPath))
                {
                    string? dir = Path.GetDirectoryName(step.TargetPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                    File.Copy(step.BackupPath, step.TargetPath, overwrite: true);
                    if (!string.IsNullOrEmpty(step.OriginalHash))
                    {
                        string restoredHash = PackageManifest.ComputeFileSha256(step.TargetPath);
                        if (!string.Equals(restoredHash, step.OriginalHash, StringComparison.OrdinalIgnoreCase))
                        {
                            InstallerLogger.LogErr($"Restored deleted file SHA-256 mismatch! Expected {step.OriginalHash}, got {restoredHash}");
                            return false;
                        }
                    }
                    return true;
                }
                return false;

            case "CreateDir":
                if (Directory.Exists(step.TargetPath))
                {
                    if (!Directory.EnumerateFileSystemEntries(step.TargetPath).Any())
                    {
                        Directory.Delete(step.TargetPath, recursive: false);
                    }
                }
                return true;

            case "SaveStateFile":
            case "SaveManifestFile":
                if (!string.IsNullOrEmpty(step.OriginalHash) &&
                    (string.IsNullOrEmpty(step.BackupPath) || !File.Exists(step.BackupPath)))
                {
                    InstallerLogger.LogErr($"Rollback backup is missing: {step.BackupPath}");
                    return false;
                }

                if (!string.IsNullOrEmpty(step.BackupPath) && File.Exists(step.BackupPath))
                {
                    File.Copy(step.BackupPath, step.TargetPath, overwrite: true);
                    if (!string.IsNullOrEmpty(step.OriginalHash))
                    {
                        string restoredHash = PackageManifest.ComputeFileSha256(step.TargetPath);
                        if (!string.Equals(restoredHash, step.OriginalHash, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                }
                else if (File.Exists(step.TargetPath))
                {
                    // No prior state existed, remove created file
                    File.Delete(step.TargetPath);
                }
                return true;

            case "RegisterWindowsUninstall":
                WindowsRegistration.Unregister();
                return true;

            case DesktopProtocolRegistration.StepName:
                return DesktopProtocolRegistration.Rollback(step);

            case AutostartRegistration.StepChange:
            case AutostartRegistration.StepRemove:
                // The startup entry returns to the value recorded before the step.
                return AutostartRegistration.Rollback(step);

            case "CreateThirdPartyBackup":
                if (!string.IsNullOrEmpty(step.BackupPath) && File.Exists(step.BackupPath))
                {
                    // If target is missing, restore
                    if (!File.Exists(step.TargetPath))
                    {
                        if (!pluginFiles.RestoreVerified(step.BackupPath, step.TargetPath, step.OriginalHash))
                            return false;
                    }

                    // If target matches original hash, safe to delete redundant persistent backup
                    if (File.Exists(step.TargetPath) && !string.IsNullOrEmpty(step.OriginalHash))
                    {
                        string currentHash = PackageManifest.ComputeFileSha256(step.TargetPath);
                        if (string.Equals(currentHash, step.OriginalHash, StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(step.BackupPath); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            { return ElevatedHelperRunner.DeletePluginFileElevated(step.BackupPath); }
                        }
                    }
                }
                return true;

            default:
                InstallerLogger.LogWarn($"Unknown transaction operation during rollback: {step.Operation}");
                return true;
        }
    }
}
