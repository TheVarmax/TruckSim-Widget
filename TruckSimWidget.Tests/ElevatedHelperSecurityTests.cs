using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using TruckSimWidget.ElevatedHelper;

namespace TruckSimWidget.Tests;

public class ElevatedHelperSecurityTests
{
    private static readonly List<string> TestAllowedRoots = new()
    {
        @"C:\Games\Euro Truck Simulator 2",
        @"D:\SteamLibrary\steamapps\common\American Truck Simulator"
    };

    // Since 1.6.5 a game root is trusted only if it holds a game executable and no part of
    // its path is owned or writable by the current (non-elevated) user. A test cannot create
    // such a root, so a fake root in the user's temp dir must be rejected even for the
    // exact whitelisted plugin files.
    [Theory]
    [InlineData("eurotrucks2.exe", @"bin\win_x64\plugins\scs-telemetry.dll", false)]
    [InlineData("eurotrucks2.exe", @"bin\win_x64\plugins\scs-telemetry.dll.trucksim_backup", false)]
    [InlineData("eurotrucks2.exe", @"bin\win_x64\plugins\scs-telemetry.dll.backup_20260919_120000.bak", false)]
    [InlineData("amtrucks.exe", @"bin\win_x64\plugins\scs-telemetry.dll", false)]
    [InlineData("eurotrucks2.exe", @"bin\win_x64\plugins", true)]
    [InlineData("amtrucks.exe", @"bin\win_x64\plugins", true)]
    public void IsAllowedPath_UserWritableGameRoot_Rejected(string gameExe, string relativePath, bool isDirectory)
    {
        string root = CreateFakeGameRoot(gameExe);
        try
        {
            bool actual = Program.IsAllowedPath(Path.Combine(root, relativePath), isDirectory, isSourceOnly: false, new List<string> { root });
            Assert.False(actual);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(@"C:\Games\Euro Truck Simulator 2\bin\win_x64\plugins\arbitrary.dll")] // Arbitrary DLL in game dir
    [InlineData(@"C:\Games\Euro Truck Simulator 2\bin\win_x64\plugins\scs-telemetry.dll.other")] // Prefix match bypass
    [InlineData(@"C:\Games\Euro Truck Simulator 2\bin\win_x64\eurotrucks2.exe")] // Game exe
    [InlineData(@"C:\Games\Euro Truck Simulator 2\bin\win_x64\plugins\malware.exe")] // Exe in plugin dir
    [InlineData(@"C:\Games\Euro Truck Simulator 2000\bin\win_x64\plugins\scs-telemetry.dll")] // Directory boundary bypass
    [InlineData(@"C:\OtherGame\bin\win_x64\plugins\scs-telemetry.dll")] // Root not in allowed list
    public void IsAllowedPath_GameScopeViolations_Rejected(string path)
    {
        bool actual = Program.IsAllowedPath(path, isDirectory: false, isSourceOnly: false, TestAllowedRoots);
        Assert.False(actual);
    }

    // Since 1.6.5 the helper no longer writes into the widget's LocalAppData folder.
    [Fact]
    public void IsAllowedPath_WidgetScope_LocalAppDataFilesRejected()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string journal = Path.Combine(localAppData, @"TruckSimWidget\installer\transaction_journal.json");
        string staging = Path.Combine(localAppData, @"TruckSimWidget\installer\staging\ETS2_rollback_20260919_120000.dll");
        string stateStaging = Path.Combine(localAppData, @"TruckSimWidget\installer\staging\state_rollback_20260919_120000.json");
        string helper = Path.Combine(localAppData, @"Programs\TruckSimWidget\ElevatedHelper.exe");

        Assert.False(Program.IsAllowedPath(journal, isDirectory: false, isSourceOnly: false, null));
        Assert.False(Program.IsAllowedPath(staging, isDirectory: false, isSourceOnly: false, null));
        Assert.False(Program.IsAllowedPath(stateStaging, isDirectory: false, isSourceOnly: false, null));
        Assert.False(Program.IsAllowedPath(helper, isDirectory: false, isSourceOnly: false, null));
    }

    [Fact]
    public void IsAllowedPath_WidgetScope_RejectsUnauthorizedFile()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string badFile = Path.Combine(localAppData, @"TruckSimWidget\installer\malicious.exe");
        Assert.False(Program.IsAllowedPath(badFile, isDirectory: false, isSourceOnly: false, null));
    }

    [Fact]
    public void IsAllowedPath_TempDir_AllowedAsSourceOnly()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "scs-telemetry.dll");
        // As source: allowed
        Assert.True(Program.IsAllowedPath(tempFile, isDirectory: false, isSourceOnly: true, null));
        // As destination: rejected
        Assert.False(Program.IsAllowedPath(tempFile, isDirectory: false, isSourceOnly: false, null));
    }

    [Theory]
    [InlineData(@"\\attacker\share\scs-telemetry.dll", false)] // UNC path
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts", false)] // Windows system directory
    [InlineData(@"C:\Windows\explorer.exe", false)] // Windows directory
    [InlineData(@"C:\", true)] // Drive root
    [InlineData(@"C:\Games\Euro Truck Simulator 2\bin\win_x64\plugins\..\..\..\cmd.exe", false)] // Directory traversal
    [InlineData(@"C:\Games\Euro Truck Simulator 2\bin\win_x64\plugins\*.dll", false)] // Wildcard *
    [InlineData(@"C:\Games\Euro Truck Simulator 2\bin\win_x64\plugins\test?.dll", false)] // Wildcard ?
    [InlineData(@"", false)] // Empty
    [InlineData(@"relative\path\scs-telemetry.dll", false)] // Relative path
    public void IsAllowedPath_ForbiddenOrDangerousPaths_Rejected(string path, bool isDirectory)
    {
        bool actual = Program.IsAllowedPath(path, isDirectory, isSourceOnly: false, TestAllowedRoots);
        Assert.False(actual);
    }

    [Fact]
    public void ExecuteRmdir_EmptyDirInUserWritableRoot_FailsWithForbiddenAndPreservesDirectory()
    {
        string root = CreateFakeGameRoot("eurotrucks2.exe");
        string pluginDir = Path.Combine(root, "bin", "win_x64", "plugins");

        try
        {
            int code = Program.Main(new[] { "rmdir", pluginDir, "--allow-root", root });
            Assert.Equal(2, code); // EXIT_PATH_FORBIDDEN: root is not trusted
            Assert.True(Directory.Exists(pluginDir));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ExecuteRmdir_NonEmptyDirInUserWritableRoot_FailsWithForbiddenAndPreservesContents()
    {
        string root = CreateFakeGameRoot("eurotrucks2.exe");
        string pluginDir = Path.Combine(root, "bin", "win_x64", "plugins");
        string file = Path.Combine(pluginDir, "scs-telemetry.dll");
        File.WriteAllText(file, "content");

        try
        {
            int code = Program.Main(new[] { "rmdir", pluginDir, "--allow-root", root });
            Assert.Equal(2, code); // EXIT_PATH_FORBIDDEN: root is not trusted
            Assert.True(Directory.Exists(pluginDir));
            Assert.True(File.Exists(file));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ExecuteRmdir_OutsideAllowedRoot_FailsWithForbidden()
    {
        string root = Path.Combine(Path.GetTempPath(), "tsw_rmdir_root_" + Guid.NewGuid().ToString("N"));
        string pluginDir = Path.Combine(root, "bin", "win_x64", "plugins");
        Directory.CreateDirectory(pluginDir);

        try
        {
            int code = Program.Main(new[] { "rmdir", pluginDir, "--allow-root", @"C:\OtherGame" });
            Assert.Equal(2, code); // EXIT_PATH_FORBIDDEN
            Assert.True(Directory.Exists(pluginDir));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    // Fake game install in the user's temp dir: has the game executable and plugin folder,
    // but is owned by the current user, so the helper must not trust it.
    private static string CreateFakeGameRoot(string gameExe)
    {
        string root = Path.Combine(Path.GetTempPath(), "tsw_game_root_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "bin", "win_x64", "plugins"));
        File.WriteAllText(Path.Combine(root, "bin", "win_x64", gameExe), "fake");
        return root;
    }
}
