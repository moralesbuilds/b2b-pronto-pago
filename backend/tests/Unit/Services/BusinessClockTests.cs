using Microsoft.Extensions.Options;
using ProntoPago.Backend.Services;

namespace ProntoPago.Backend.Tests.Unit.Services;

public class BusinessClockTests
{
    /// <summary>
    /// TimeProvider controlable para simular el paso del tiempo real.
    /// </summary>
    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(-5);
    private static readonly DateTimeOffset RealStart = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Now_WithStartTime_StartsAtConfiguredTimeAndAdvancesWithRealTime()
    {
        var time = new ManualTimeProvider(RealStart);
        var clock = new BusinessClock(Options.Create(new BusinessOptions
        {
            StartTime = new DateTimeOffset(2026, 3, 2, 10, 0, 0, BusinessOffset),
            UtcOffset = BusinessOffset,
        }), time);

        Assert.Equal(new DateTimeOffset(2026, 3, 2, 10, 0, 0, BusinessOffset), clock.Now);
        Assert.Equal(BusinessOffset, clock.Now.Offset);

        time.UtcNow = RealStart.AddMinutes(16);
        Assert.Equal(new DateTimeOffset(2026, 3, 2, 10, 16, 0, BusinessOffset), clock.Now);
    }

    [Fact]
    public void Now_WithoutStartTime_UsesRealTimeInBusinessOffset()
    {
        var clock = new BusinessClock(Options.Create(new BusinessOptions { UtcOffset = BusinessOffset }),
            new ManualTimeProvider(RealStart));

        Assert.Equal(RealStart, clock.Now);
        Assert.Equal(BusinessOffset, clock.Now.Offset);
    }

    [Fact]
    public void Today_UsesBusinessTimeZone()
    {
        // 2026-03-03 02:00 UTC sigue siendo 2026-03-02 en UTC-5.
        var clock = new BusinessClock(Options.Create(new BusinessOptions
        {
            StartTime = new DateTimeOffset(2026, 3, 3, 2, 0, 0, TimeSpan.Zero),
            UtcOffset = BusinessOffset,
        }), new ManualTimeProvider(RealStart));

        Assert.Equal(new DateOnly(2026, 3, 2), ((IBusinessClock)clock).Today);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-03-09")]
    [InlineData(" 2026-03-09 , 2026-05-01 ")]
    public void TryParseHolidays_WithValidList_Succeeds(string? holidays)
    {
        Assert.True(new BusinessOptions { Holidays = holidays }.TryParseHolidays(out _));
    }

    [Theory]
    [InlineData("2026-13-01")]
    [InlineData("09/03/2026")]
    [InlineData("2026-03-09;2026-05-01")]
    public void TryParseHolidays_WithInvalidList_Fails(string holidays)
    {
        Assert.False(new BusinessOptions { Holidays = holidays }.TryParseHolidays(out _));
    }
}
