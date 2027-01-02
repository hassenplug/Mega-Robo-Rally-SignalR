using MRR.Services;
using Xunit;

namespace MRR.Tests;

/// <summary>DataService.AverageFlagOrder: the results pages' "Order" column.</summary>
public class GameResultsTests
{
    [Fact]
    public void Order_is_one_plus_the_robots_that_touched_the_flag_first()
    {
        // Flag 1: robots 1, 2, 3. Flag 2: robots 2, 1.
        var order = DataService.AverageFlagOrder(new[] { (1, 1), (2, 1), (2, 2), (3, 1), (1, 2) });

        Assert.Equal(1.5, order[1]);   // 1st, 2nd
        Assert.Equal(1.5, order[2]);   // 2nd, 1st
        Assert.Equal(3.0, order[3]);   // 3rd
    }

    [Fact]
    public void Each_lap_is_compared_with_the_same_lap()
    {
        // Robot 1 laps a one-flag board before robot 2 touches it: still 1st on lap 2, and robot 2
        // is 2nd on lap 1, not 3rd.
        var order = DataService.AverageFlagOrder(new[] { (1, 1), (1, 1), (2, 1) });

        Assert.Equal(1.0, order[1]);
        Assert.Equal(2.0, order[2]);
    }

    [Fact]
    public void Robot_without_a_flag_is_left_out_and_averages_round_to_one_decimal()
    {
        // Robot 2: 2nd, 2nd, 1st = 1.67.
        var order = DataService.AverageFlagOrder(new[] { (1, 1), (2, 1), (1, 2), (2, 2), (2, 3) });

        Assert.Equal(1.7, order[2]);
        Assert.False(order.ContainsKey(3));
    }
}
