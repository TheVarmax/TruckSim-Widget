using System.IO;
using ETSOverlay;
using Xunit;
namespace TruckSimWidget.Tests;

public sealed class TripFileTests
{
    [Fact]
    public void PersistentLockPreservesPreviousCopyAndReportsFailure()
    {
        var path = Path.GetTempFileName();
        var errors = new List<string>();
        var files = new TripFiles(errors.Add);
        try
        {
            File.WriteAllText(path, "old");
            using (var reader = File.OpenRead(path))
            {
                files.Save(path, "first");
                files.Flush();
                Assert.Single(errors);
                Assert.Equal("old", TripFiles.Read(path));
            }
            files.Save(path, "last");
            Assert.Equal("last", TripFiles.Read(path));
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [Theory]
    [InlineData("save")]
    [InlineData("newer")]
    [InlineData("delete")]
    [InlineData("reuse")]
    public async Task BusyDestinationHonorsLastOperation(string mode)
    {
        var path = Path.GetTempFileName();
        var errors = new List<string>();
        var files = new TripFiles(errors.Add);
        try
        {
            File.WriteAllText(path, "old");
            using (var reader = File.OpenRead(path))
            {
                files.Save(path, "first");
                await Task.Delay(45);
                Assert.Equal("old", TripFiles.Read(path));
                if (mode == "newer") files.Save(path, "last");
                if (mode is "delete" or "reuse") files.Delete(path);
            }
            if (mode == "reuse") files.Save(path, "last");
            files.Flush();
            await Task.Delay(120);
            Assert.Empty(errors);
            Assert.False(File.Exists(path + ".tmp"));
            if (mode == "delete") Assert.False(File.Exists(path));
            else Assert.Equal(mode == "save" ? "first" : "last", TripFiles.Read(path));
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }
}
