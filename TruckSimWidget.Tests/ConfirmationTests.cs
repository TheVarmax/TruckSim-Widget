using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

public class ConfirmationTests
{
    [Theory]
    [InlineData(true, false, false, true, true)]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, false, false, false, false)]
    public void FallingDeliveryRequiresSimultaneousConfirmedEnd(bool cargo, bool stillOnJob, bool cancelled, bool changeFinish, bool accepted)
    {
        foreach (bool initialFinish in new[]{true,false})
        {
            var tracker = new JobEventTracker();
            var active = new JobFlags(true,true,initialFinish,true,false);
            var end = new JobFlags(true,stillOnJob,initialFinish ^ changeFinish,false,cancelled);
            Assert.Equal(JobEvent.None,tracker.Observe(active,1000,cargo));
            Assert.Equal(JobEvent.None,tracker.Observe(active,5000,cargo));
            Assert.Equal(accepted ? JobEvent.Delivered : JobEvent.None,tracker.Observe(end,5100,cargo));
            Assert.NotEqual(JobEvent.Delivered,tracker.Observe(end,5200,cargo));
        }
    }
    private const string Start = "- Starting delivery 1798509378 (external_contracts : amsterdam > keflavik)";
    private const string End = "- Delivered 1798509378";

    [Theory]
    [InlineData(End, true)]
    [InlineData("- Delivered 179850937", false)]
    [InlineData("- Cancelled 1798509378", false)]
    [InlineData("- Delivered bus 1798509378", false)]
    [InlineData("- Delivered save, now trying load data from save file", false)]
    public void MissingPulseNeedsExactFinishAndPriorActivity(string line, bool accept)
    {
        var tracker = new DeliveryConfirmation();
        const string id = "1798509378";
        var log = TrucksBookLog.Parse([Start,line," - Delivered save, now trying load data from save file"],false);
        tracker.ObserveSdk(true,false,100);
        Assert.False(tracker.Confirm(log,id,150));
        Assert.False(tracker.Confirm(TrucksBookLog.Parse([Start],false),id,160));
        Assert.False(tracker.Confirm(log,id,200));
        tracker.ObserveSdk(false,false,250);
        Assert.Equal(accept, tracker.Confirm(log,id,300));
        Assert.False(tracker.Confirm(log,id,400));
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("session")]
    [InlineData("stale")]
    [InlineData("profile")]
    [InlineData("different")]
    [InlineData("next")]
    public void OldFinishCannotCloseAnotherRecord(string mode)
    {
        var tracker = new DeliveryConfirmation();
        const string id = "1798509378";
        tracker.ObserveSdk(true,false,100);
        tracker.Confirm(TrucksBookLog.Parse([Start],false),id,150);
        if(mode=="session") tracker.Reset();
        tracker.ObserveSdk(false,mode=="cancel",200);
        var log = TrucksBookLog.Parse([Start,End, mode switch {"profile"=>"New profile selected","next"=>Start,_=>"ok"}],false);
        Assert.False(tracker.Confirm(log,mode=="different"?"123":id,mode=="stale"?11000:300));
    }
}
