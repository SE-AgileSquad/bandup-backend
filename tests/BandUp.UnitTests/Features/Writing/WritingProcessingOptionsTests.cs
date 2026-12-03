using BandUp.Application.Features.Writing.Finalization;

namespace BandUp.UnitTests.Features.Writing;

public sealed class WritingProcessingOptionsTests
{
    [Fact]
    public void DefaultsAllowOneRequestPerLeaseAndTwoAttempts()
    {
        var defaults = new WritingProcessingOptions();
        Assert.True(defaults.IsValid());
        Assert.Equal(TimeSpan.FromSeconds(45), defaults.RequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(60), defaults.LeaseDuration);
        Assert.Equal(2, defaults.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(120), defaults.TotalDeadline);
        Assert.Equal(TimeSpan.FromSeconds(2), defaults.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(1), defaults.RecoveryPollInterval);
        Assert.Equal(1, defaults.Concurrency);
    }

    [Fact]
    public void RejectsInconsistentTimingAndNonPositiveBudgets()
    {
        WritingProcessingOptions[] invalid =
        [
            new() { RequestTimeout = TimeSpan.FromSeconds(60) },
            new() { TotalDeadline = TimeSpan.FromSeconds(59) },
            new() { RetryDelay = TimeSpan.FromSeconds(76) },
            new() { RetryDelay = TimeSpan.Zero },
            new() { RecoveryPollInterval = TimeSpan.Zero },
            new() { MaxAttempts = 0 },
            new() { Concurrency = 0 }
        ];
        Assert.All(invalid, options => Assert.False(options.IsValid()));
    }

    [Theory]
    [InlineData(49, 70, false)]
    [InlineData(50, 70, true)]
    [InlineData(50, 71, false)]
    public void LeaseAndRetryDelayMustLeaveRoomForTheSettlementMargin(int leaseSeconds, int retrySeconds, bool valid)
    {
        var options = new WritingProcessingOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(leaseSeconds),
            RetryDelay = TimeSpan.FromSeconds(retrySeconds)
        };

        Assert.Equal(valid, options.IsValid());
    }
}
