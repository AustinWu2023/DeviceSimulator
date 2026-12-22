namespace MqttBrokerManagement.Tests;

public class PublishRulesTests
{
    [Theory]
    [InlineData(1, 1000)]
    [InlineData(1.5, 1500)]
    [InlineData(2.001, 2001)]
    [InlineData(1e12, int.MaxValue)]
    [InlineData(-1e12, int.MinValue)]
    public void Seconds_convert_to_milliseconds_without_losing_decimals(double seconds, int expected) =>
        Assert.Equal(expected, PublishInterval.FromSeconds(seconds));

    [Theory]
    [InlineData(1000)]
    [InlineData(1500)]
    [InlineData(1999)]
    [InlineData(3_600_000)]
    public void Interval_is_unchanged_after_being_shown_in_seconds_and_saved_again(int intervalMs) =>
        Assert.Equal(intervalMs, PublishInterval.FromSeconds(PublishInterval.ToSeconds(intervalMs)));

    [Fact]
    public void Interval_outside_the_allowed_range_is_reported()
    {
        Assert.Null(PublishInterval.GetValidationError(1000));
        Assert.Null(PublishInterval.GetValidationError(3_600_000));
        Assert.NotNull(PublishInterval.GetValidationError(999));
        Assert.NotNull(PublishInterval.GetValidationError(3_600_001));
    }

    [Fact]
    public void Topic_segments_are_normalized_and_blank_ones_skipped()
    {
        Assert.Equal("a/b/CNC-01", TopicPath.Join(" /a/b/ ", "CNC-01"));
        Assert.Equal("CNC-01", TopicPath.Join(null, " ", "/", "CNC-01"));
        Assert.True(TopicPath.ContainsWildcard("a/#"));
        Assert.False(TopicPath.ContainsWildcard(null));
    }
}
