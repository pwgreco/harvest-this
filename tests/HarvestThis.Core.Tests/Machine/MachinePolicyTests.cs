using HarvestThis.Core.Activity;
using HarvestThis.Core.Machine;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Settings;

namespace HarvestThis.Core.Tests.Machine;

public class MachinePolicyTests
{
    [Fact]
    public void Holds_on_battery_or_metered_by_default()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.PauseOnBattery);
        Assert.True(defaults.PauseOnMetered);
        Assert.Null(MachinePolicy.HoldReason(MachineState.Unknown, defaults));
        Assert.Equal("on battery", MachinePolicy.HoldReason(new MachineState(true, false), defaults));
        Assert.Equal("metered connection", MachinePolicy.HoldReason(new MachineState(false, true), defaults));
        Assert.Equal("on battery", MachinePolicy.HoldReason(new MachineState(true, true), defaults));
    }

    [Fact]
    public void Each_hold_can_be_turned_off()
    {
        var state = new MachineState(true, true);
        Assert.Equal("metered connection", MachinePolicy.HoldReason(state, new AppSettings { PauseOnBattery = false }));
        Assert.Equal("on battery", MachinePolicy.HoldReason(state, new AppSettings { PauseOnMetered = false }));
        Assert.Null(MachinePolicy.HoldReason(state, new AppSettings { PauseOnBattery = false, PauseOnMetered = false }));
    }

    [Theory]
    [InlineData(ConnectionCost.Unknown, false)]
    [InlineData(ConnectionCost.Unrestricted, false)]
    [InlineData(ConnectionCost.Unrestricted | ConnectionCost.Congested, false)]
    [InlineData(ConnectionCost.Fixed, true)]
    [InlineData(ConnectionCost.Variable, true)]
    [InlineData(ConnectionCost.Unrestricted | ConnectionCost.Roaming, true)]
    [InlineData(ConnectionCost.Fixed | ConnectionCost.ApproachingDataLimit, true)]
    [InlineData(ConnectionCost.Unrestricted | ConnectionCost.OverDataLimit, true)]
    public void Decodes_connection_cost(uint cost, bool metered) => Assert.Equal(metered, ConnectionCost.IsMetered(cost));

    [Fact]
    public void Status_says_why_decoys_wait()
    {
        Assert.Equal("Waiting (on battery)", StatusText.State(false, ScheduleState.Active, true, null, "on battery"));
        Assert.Equal("Paused", StatusText.State(true, ScheduleState.Active, true, null, "on battery")); // the user's pause comes first
        Assert.Equal("Running", StatusText.State(false, ScheduleState.Active, true, null));
    }
}
