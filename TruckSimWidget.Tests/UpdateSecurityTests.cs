using System.IO;
using Xunit;
using ETSOverlay;

namespace TruckSimWidget.Tests;

public class UpdateSecurityTests
{
    [Theory]
    [InlineData("a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2", "a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2")]
    [InlineData("A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5F6A1B2", "a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2")]
    [InlineData("sha256:a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2", "a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2")]
    [InlineData("SHA256:A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5F6A1B2", "a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2")]
    [InlineData("  sha256:a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2  ", "a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2")]
    public void NormalizeSha256_ValidHash_ReturnsNormalizedLowercaseHex(string input, string expected)
    {
        string actual = MainWindow.NormalizeSha256(input);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid_hash")]
    [InlineData("a1b2c3d4")] // too short
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")] // non-hex
    [InlineData("sha256:123")]
    public void NormalizeSha256_InvalidInput_ReturnsEmptyString(string? input)
    {
        string actual = MainWindow.NormalizeSha256(input);
        Assert.Equal(string.Empty, actual);
    }

    [Fact]
    public void ExtractSha256FromChecksumText_StandardFormat_ExtractsCorrectHash()
    {
        string text = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  TruckSimWidgetSetup-1.6.4-beta.1.exe";
        string extracted = MainWindow.ExtractSha256FromChecksumText(text, "TruckSimWidgetSetup-1.6.4-beta.1.exe");
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", extracted);
    }

    [Fact]
    public void ExtractSha256FromChecksumText_BinaryAsteriskFormat_ExtractsCorrectHash()
    {
        string text = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855 *TruckSimWidgetSetup-1.6.4-beta.1.exe";
        string extracted = MainWindow.ExtractSha256FromChecksumText(text, "TruckSimWidgetSetup-1.6.4-beta.1.exe");
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", extracted);
    }

    [Fact]
    public void ExtractSha256FromChecksumText_MultiLineChecksums_MatchesCorrectAsset()
    {
        string text = @"
d41d8cd98f00b204e9800998ecf8427e00000000000000000000000000000000  other-file.zip
e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  TruckSimWidgetSetup-1.6.4-beta.1.exe
ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  something-else.exe
";
        string extracted = MainWindow.ExtractSha256FromChecksumText(text, "TruckSimWidgetSetup-1.6.4-beta.1.exe");
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", extracted);
    }

    [Fact]
    public void ExtractSha256FromChecksumText_OnlyHashPresent_ExtractsHash()
    {
        string text = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855\n";
        string extracted = MainWindow.ExtractSha256FromChecksumText(text, "TruckSimWidgetSetup-1.6.4-beta.1.exe");
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", extracted);
    }

    [Fact]
    public void ExtractSha256FromChecksumText_MismatchingAssetName_ReturnsEmpty()
    {
        string text = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  SomeOtherInstaller.exe";
        string extracted = MainWindow.ExtractSha256FromChecksumText(text, "TruckSimWidgetSetup-1.6.4-beta.1.exe");
        Assert.Equal(string.Empty, extracted);
    }

    [Fact]
    public void CheckUpdateSimulationArgs_FlagWithoutPath_EnablesSimulation()
    {
        MainWindow._isUpdateSimulationActive = false;
        MainWindow._simulationInstallerPath = null;
        MainWindow._simulationVersion = null;

        string[] args = new[] { "TruckSim Widget.exe", "--simulate-update" };
        bool result = MainWindow.CheckUpdateSimulationArgs(args);

        Assert.True(result);
        Assert.True(MainWindow._isUpdateSimulationActive);
        Assert.Null(MainWindow._simulationInstallerPath);
    }

    [Fact]
    public void CheckUpdateSimulationArgs_FlagWithPathAndVersion_ParsesCorrectly()
    {
        MainWindow._isUpdateSimulationActive = false;
        MainWindow._simulationInstallerPath = null;
        MainWindow._simulationVersion = null;

        string[] args = new[]
        {
            "TruckSim Widget.exe",
            "--test-update",
            @"C:\Custom\TruckSimWidgetSetup-2.0.0.exe",
            "--simulate-version",
            "2.0.0"
        };
        bool result = MainWindow.CheckUpdateSimulationArgs(args);

        Assert.True(result);
        Assert.Equal(@"C:\Custom\TruckSimWidgetSetup-2.0.0.exe", MainWindow._simulationInstallerPath);
        Assert.Equal("2.0.0", MainWindow._simulationVersion);
    }

    [Fact]
    public void CheckUpdateSimulationArgs_EqualSignFormat_ParsesCorrectly()
    {
        MainWindow._isUpdateSimulationActive = false;
        MainWindow._simulationInstallerPath = null;
        MainWindow._simulationVersion = null;

        string[] args = new[]
        {
            "TruckSim Widget.exe",
            @"--simulate-update=C:\Releases\TruckSimWidgetSetup.exe",
            "--simulate-version=3.0.0"
        };
        bool result = MainWindow.CheckUpdateSimulationArgs(args);

        Assert.True(result);
        Assert.Equal(@"C:\Releases\TruckSimWidgetSetup.exe", MainWindow._simulationInstallerPath);
        Assert.Equal("3.0.0", MainWindow._simulationVersion);
    }

    [Fact]
    public void ComputeFileSha256_ComputesCorrectHash()
    {
        string tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(tempFile, System.Text.Encoding.UTF8.GetBytes("test content"));
            string hash = MainWindow.ComputeFileSha256(tempFile);

            // sha256("test content") = 6ae8a75555209fd6c44157c0aed8016e763ff435a19cf186f76863140143ff72
            Assert.Equal("6ae8a75555209fd6c44157c0aed8016e763ff435a19cf186f76863140143ff72", hash);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void FindCandidateInstaller_FindsInstallerInDirectory()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TSW_TestReleases_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string fakeInstaller = Path.Combine(tempDir, "TruckSimWidgetSetup-1.6.4.exe");
            File.WriteAllText(fakeInstaller, "MZ dummy executable");

            string? found = MainWindow.FindCandidateInstaller(desktopReleases: tempDir);

            Assert.NotNull(found);
            Assert.Equal(Path.GetFullPath(fakeInstaller), Path.GetFullPath(found));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
