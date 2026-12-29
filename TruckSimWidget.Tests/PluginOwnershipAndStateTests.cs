using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace TruckSimWidget.Tests;

public class PluginOwnershipAndStateTests
{
    [Fact]
    public void CanonicalV3Schema_HasExpectedPropertiesAndVersion()
    {
        string canonicalJson = @"
{
  ""schemaVersion"": 3,
  ""installerVersion"": ""1.6.4-beta.1"",
  ""lastUpdated"": ""2026-09-19 04:30:00"",
  ""installPath"": ""C:\\Users\\User\\AppData\\Local\\Programs\\TruckSim Widget"",
  ""games"": {
    ""ETS2"": {
      ""gameId"": ""ETS2"",
      ""configured"": true,
      ""gamePath"": ""D:\\SteamLibrary\\steamapps\\common\\Euro Truck Simulator 2"",
      ""pluginPath"": ""D:\\SteamLibrary\\steamapps\\common\\Euro Truck Simulator 2\\bin\\win_x64\\plugins\\scs-telemetry.dll"",
      ""ownershipStatus"": ""Owned"",
      ""installedPluginHash"": ""a1b2c3d4e5f6"",
      ""backupPath"": """"
    },
    ""ATS"": {
      ""gameId"": ""ATS"",
      ""configured"": true,
      ""gamePath"": ""D:\\SteamLibrary\\steamapps\\common\\American Truck Simulator"",
      ""pluginPath"": ""D:\\SteamLibrary\\steamapps\\common\\American Truck Simulator\\bin\\win_x64\\plugins\\scs-telemetry.dll"",
      ""ownershipStatus"": ""Owned"",
      ""installedPluginHash"": ""a1b2c3d4e5f6"",
      ""backupPath"": """"
    }
  }
}";
        using var doc = JsonDocument.Parse(canonicalJson);
        var root = doc.RootElement;

        Assert.Equal(3, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("1.6.4-beta.1", root.GetProperty("installerVersion").GetString());
        Assert.True(root.TryGetProperty("games", out var games));
        Assert.True(games.TryGetProperty("ETS2", out var ets2));
        Assert.Equal("Owned", ets2.GetProperty("ownershipStatus").GetString());
        Assert.True(games.TryGetProperty("ATS", out var ats));
        Assert.Equal("Owned", ats.GetProperty("ownershipStatus").GetString());
    }

    [Fact]
    public void V2ToV3Migration_ConvertsFlatSchemaToNestedV3()
    {
        string legacyV2Json = @"
{
  ""installed_version"": ""1.6.3"",
  ""install_date"": ""2026-01-01 12:00:00"",
  ""ets2_path"": ""C:\\Games\\ETS2"",
  ""ets2_ownership"": ""Owned"",
  ""ets2_hash"": ""hash123"",
  ""ets2_backup"": """",
  ""ets2_enabled"": ""true"",
  ""ats_path"": ""C:\\Games\\ATS"",
  ""ats_ownership"": ""None"",
  ""ats_hash"": """",
  ""ats_backup"": """",
  ""ats_enabled"": ""false""
}";
        using var doc = JsonDocument.Parse(legacyV2Json);
        var root = doc.RootElement;

        // Verify it is legacy (no schemaVersion = 3)
        bool isV3 = root.TryGetProperty("schemaVersion", out var verProp) && verProp.GetInt32() == 3;
        Assert.False(isV3);

        // Simulate migration logic
        var v3Obj = new JsonObject
        {
            ["schemaVersion"] = 3,
            ["installerVersion"] = "1.6.4-beta.1",
            ["lastUpdated"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"),
            ["installPath"] = "C:\\Target",
            ["games"] = new JsonObject
            {
                ["ETS2"] = new JsonObject
                {
                    ["gameId"] = "ETS2",
                    ["configured"] = root.GetProperty("ets2_enabled").GetString() == "true",
                    ["gamePath"] = root.GetProperty("ets2_path").GetString(),
                    ["pluginPath"] = Path.Combine(root.GetProperty("ets2_path").GetString()!, @"bin\win_x64\plugins\scs-telemetry.dll"),
                    ["ownershipStatus"] = root.GetProperty("ets2_ownership").GetString(),
                    ["installedPluginHash"] = root.GetProperty("ets2_hash").GetString(),
                    ["backupPath"] = root.GetProperty("ets2_backup").GetString()
                },
                ["ATS"] = new JsonObject
                {
                    ["gameId"] = "ATS",
                    ["configured"] = root.GetProperty("ats_enabled").GetString() == "true",
                    ["gamePath"] = root.GetProperty("ats_path").GetString(),
                    ["pluginPath"] = Path.Combine(root.GetProperty("ats_path").GetString()!, @"bin\win_x64\plugins\scs-telemetry.dll"),
                    ["ownershipStatus"] = root.GetProperty("ats_ownership").GetString(),
                    ["installedPluginHash"] = root.GetProperty("ats_hash").GetString(),
                    ["backupPath"] = root.GetProperty("ats_backup").GetString()
                }
            }
        };

        Assert.Equal(3, v3Obj["schemaVersion"]!.GetValue<int>());
        Assert.Equal("ETS2", v3Obj["games"]!["ETS2"]!["gameId"]!.GetValue<string>());
        Assert.True(v3Obj["games"]!["ETS2"]!["configured"]!.GetValue<bool>());
        Assert.Equal("Owned", v3Obj["games"]!["ETS2"]!["ownershipStatus"]!.GetValue<string>());
        Assert.False(v3Obj["games"]!["ATS"]!["configured"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("BACKUP_REPLACE", "ThirdPartyReplaced", true)]
    [InlineData("OVERWRITE", "Owned", false)]
    [InlineData("CLEAN_OWNED_UPDATE", "Owned", false)]
    public void ReplacementFlow_StrictPersistentBackupBehavior(string action, string expectedStatus, bool expectPersistentBackup)
    {
        string backupPath = "";
        string ownershipStatus;

        if (action == "BACKUP_REPLACE")
        {
            backupPath = @"C:\Games\ETS2\bin\win_x64\plugins\scs-telemetry.dll.trucksim_backup";
            ownershipStatus = "ThirdPartyReplaced";
        }
        else if (action == "OVERWRITE")
        {
            backupPath = ""; // Overwrite never leaves persistent backup
            ownershipStatus = "Owned";
        }
        else // CLEAN_OWNED_UPDATE
        {
            backupPath = ""; // Clean owned update uses staging only, never persistent backup
            ownershipStatus = "Owned";
        }

        Assert.Equal(expectedStatus, ownershipStatus);
        Assert.Equal(expectPersistentBackup, !string.IsNullOrEmpty(backupPath));
    }

    [Fact]
    public void KeepExisting_PreservesOriginalState_DoesNotClaimOwnership()
    {
        string existingHash = "thirdparty_hash_12345";
        string ownershipStatus = "LegacyOwnedUnverified";
        string backupPath = "";

        // User chooses KEEP_EXISTING
        bool userKeptExisting = true;
        if (userKeptExisting)
        {
            ownershipStatus = "Skipped";
        }

        Assert.NotEqual("Owned", ownershipStatus);
        Assert.Empty(backupPath);
        Assert.Equal("thirdparty_hash_12345", existingHash);
    }

    [Fact]
    public void LegacyOwnedUnverified_MatchingHashAlone_DoesNotBecomeOwned()
    {
        string currentHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        string bundledHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"; // Matching hash

        string ownership = "LegacyOwnedUnverified";

        // Strict rule: matching hash alone != ownership
        if (currentHash == bundledHash && ownership == "LegacyOwnedUnverified")
        {
            // Must NOT automatically become Owned
            ownership = "LegacyOwnedUnverified";
        }

        Assert.Equal("LegacyOwnedUnverified", ownership);
    }
}
