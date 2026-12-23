using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ETSOverlay
{
    public static class DeviceTokenStorage
    {
        internal static string? CustomStoragePath { get; set; }

        public static string StoragePath => PrimaryStoragePath;

        public static string PrimaryStoragePath => CustomStoragePath ?? Path.Combine(
            DevInstance.LocalAppData,
            "TruckSimWidget",
            "device.dat"
        );

        public static string BackupStoragePath => DevInstance.IsIsolated
            ? Path.Combine(DevInstance.LocalAppData, "TruckSimWidget", "device.backup.dat")
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "device.dat");

        private static void LogMessage(string message)
        {
            try
            {
                if (System.Windows.Application.Current?.MainWindow is MainWindow main)
                {
                    main.Dispatcher.Invoke(() => main.WriteLog(message));
                }
                else
                {
                    System.Diagnostics.Trace.WriteLine(message);
                    Console.Error.WriteLine(message);
                }
            }
            catch
            {
                System.Diagnostics.Trace.WriteLine(message);
            }
        }

        public static void SaveToken(string token)
        {
            try
            {
                byte[] plainBytes = Encoding.UTF8.GetBytes(token);
                byte[] encryptedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);

                // 1. Save to primary AppData location
                try
                {
                    var dir = Path.GetDirectoryName(PrimaryStoragePath);
                    if (!Directory.Exists(dir) && dir != null) Directory.CreateDirectory(dir);
                    var tempPath = PrimaryStoragePath + ".tmp";
                    File.WriteAllBytes(tempPath, encryptedBytes);
                    File.Move(tempPath, PrimaryStoragePath, true);
                }
                catch (Exception ex)
                {
                    LogMessage($"[DeviceTokenStorage] Failed to save primary token: {ex.Message}");
                }

                // 2. Save backup copy to BaseDirectory alongside state.dat
                try
                {
                    var dir = Path.GetDirectoryName(BackupStoragePath);
                    if (!Directory.Exists(dir) && dir != null) Directory.CreateDirectory(dir);
                    var tempPath = BackupStoragePath + ".tmp";
                    File.WriteAllBytes(tempPath, encryptedBytes);
                    File.Move(tempPath, BackupStoragePath, true);
                }
                catch (Exception ex)
                {
                    LogMessage($"[DeviceTokenStorage] Failed to save backup token: {ex.Message}");
                }
            }
            catch (Exception ex)
            {
                LogMessage($"[DeviceTokenStorage] Failed to encrypt/save token: {ex.Message}");
            }
        }


        // Browser activation succeeds only after the authoritative DPAPI file was replaced.
        // Manual key activation keeps its earlier persistence behavior.
        internal static bool TryPersistBrowserActivationToken(string token)
        {
            byte[] plaintext = Encoding.UTF8.GetBytes(token);
            try
            {
                byte[] encrypted = ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser);
                try { WriteBrowserTokenAtomically(PrimaryStoragePath, encrypted); }
                catch { return false; }

                try { WriteBrowserTokenAtomically(BackupStoragePath, encrypted); }
                catch { /* Primary is authoritative and was already stored. */ }
                return true;
            }
            catch { return false; }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }

        private static void WriteBrowserTokenAtomically(string path, byte[] encrypted)
        {
            string directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            string staging = Path.Combine(directory, ".activation-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var writer = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    writer.Write(encrypted);
                    writer.Flush(flushToDisk: true);
                }
                File.Move(staging, path, overwrite: true);
            }
            finally
            {
                try { File.Delete(staging); } catch { }
            }
        }

        public static string LoadToken()
        {
            try
            {
                // 1. Check primary location
                string token = TryLoadFromFile(PrimaryStoragePath);
                if (!string.IsNullOrEmpty(token))
                {
                    // Ensure backup exists
                    EnsureMirror(BackupStoragePath, PrimaryStoragePath);
                    return token;
                }

                // 2. Check backup BaseDirectory location
                token = TryLoadFromFile(BackupStoragePath);
                if (!string.IsNullOrEmpty(token))
                {
                    LogMessage("[DeviceTokenStorage] Recovered device token from BaseDirectory backup.");
                    EnsureMirror(PrimaryStoragePath, BackupStoragePath);
                    return token;
                }

                // 3. Migration: check legacy AppData path "TruckSim Widget"
                string legacyAppData = Path.Combine(
                    DevInstance.LocalAppData,
                    "TruckSim Widget",
                    "device.dat"
                );
                token = TryLoadFromFile(legacyAppData);
                if (!string.IsNullOrEmpty(token))
                {
                    LogMessage("[DeviceTokenStorage] Migrated device token from legacy AppData path.");
                    EnsureMirror(PrimaryStoragePath, legacyAppData);
                    EnsureMirror(BackupStoragePath, legacyAppData);
                    return token;
                }

                return string.Empty;
            }
            catch (Exception ex)
            {
                LogMessage($"[DeviceTokenStorage] Failed to load token: {ex.Message}");
                return string.Empty;
            }
        }

        private static string TryLoadFromFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return string.Empty;
                byte[] encryptedBytes = File.ReadAllBytes(path);
                if (encryptedBytes.Length == 0) return string.Empty;
                byte[] plainBytes = ProtectedData.Unprotect(encryptedBytes, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void EnsureMirror(string destinationPath, string sourcePath)
        {
            try
            {
                if (!File.Exists(destinationPath) && File.Exists(sourcePath))
                {
                    var dir = Path.GetDirectoryName(destinationPath);
                    if (!Directory.Exists(dir) && dir != null) Directory.CreateDirectory(dir);
                    File.Copy(sourcePath, destinationPath, overwrite: false);
                }
            }
            catch { }
        }

        public static void DeleteToken()
        {
            try
            {
                if (File.Exists(PrimaryStoragePath)) File.Delete(PrimaryStoragePath);
            }
            catch { }

            try
            {
                if (File.Exists(BackupStoragePath)) File.Delete(BackupStoragePath);
            }
            catch { }

            try
            {
                string legacyAppData = Path.Combine(
                    DevInstance.LocalAppData,
                    "TruckSim Widget",
                    "device.dat"
                );
                if (File.Exists(legacyAppData)) File.Delete(legacyAppData);
            }
            catch { }
        }
    }
}
