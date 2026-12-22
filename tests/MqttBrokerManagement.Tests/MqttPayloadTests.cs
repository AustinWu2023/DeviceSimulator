using System.Text.Json;

namespace MqttBrokerManagement.Tests;

public class MqttPayloadTests
{
    [Theory]
    [InlineData("O1001")]
    [InlineData("2026-01-01 10:00:00.000| 2003| EX |  SPINDLE OVERHEAT;2026-01-01 10:05:00.000| 3001| PS | 找不到加工程式")]
    [InlineData("a\"b\\c")]
    [InlineData("")]
    public void Text_is_sent_as_is_without_quotes(string text) => Assert.Equal(text, MqttPayload.Serialize(text));

    [Fact]
    public void Duration_is_sent_without_quotes() =>
        Assert.Equal("00:01:27", MqttPayload.Serialize(TimeSpan.FromSeconds(87)));

    [Fact]
    public void Numbers_and_booleans_are_sent_as_json_values()
    {
        Assert.Equal("128", MqttPayload.Serialize(128));
        Assert.Equal("true", MqttPayload.Serialize(true));
    }

    [Fact]
    public void Objects_are_sent_as_camel_case_json_with_readable_chinese()
    {
        var json = MqttPayload.Serialize(new { AlarmText = "a\"潤滑油", Missing = (string?)null });

        Assert.Contains("潤滑油", json);
        Assert.Equal("a\"潤滑油", JsonSerializer.Deserialize<JsonElement>(json).GetProperty("alarmText").GetString());
        Assert.DoesNotContain("missing", json);
    }
}
