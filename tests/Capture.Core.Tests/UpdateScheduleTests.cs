using Capture.Core.Updates;

namespace Capture.Core.Tests;

public class UpdateScheduleTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_797_000_000);

    [Fact]
    public void DueWhenNeverChecked() => Assert.True(UpdateSchedule.Due(null, Now));

    [Fact]
    public void NotDueAfter23Hours() => Assert.False(UpdateSchedule.Due(Now.AddHours(-23), Now));

    [Fact]
    public void DueAfter24Hours() => Assert.True(UpdateSchedule.Due(Now.AddHours(-24), Now));

    [Fact]
    public void DueWhenTheClockWentBackwards() => Assert.True(UpdateSchedule.Due(Now.AddDays(2), Now));
}
