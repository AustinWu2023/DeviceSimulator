using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MqttBrokerManagement.Tests;

public class BrokerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly BrokerInput Valid =
        new("Line 2", "mqtt.example.com", 1883, "user", "secret", false, "factory/line2");

    // ---------- 單一連線的規則 ----------

    [Fact]
    public void Create_normalizes_settings()
    {
        var b = Broker.Create(Valid with
        {
            Name = " Line 2 ", Host = " mqtt.example.com ", Username = " user ", DefaultTopicPrefix = " /factory/line2/ "
        }, T0);

        Assert.Equal("Line 2", b.Name);
        Assert.Equal("mqtt.example.com", b.Host);
        Assert.Equal("user", b.Username);
        Assert.Equal("factory/line2", b.DefaultTopicPrefix);
        Assert.Equal(T0, b.CreatedAt);
        Assert.True(b.HasPassword);
        Assert.False(b.IsSystem);
    }

    public static TheoryData<BrokerInput, string> InvalidInputs => new()
    {
        { Valid with { Name = " " }, "請輸入連線名稱" },
        { Valid with { Name = new string('a', 51) }, "連線名稱不可超過 50 個字" },
        { Valid with { Host = null }, "請輸入 Host" },
        { Valid with { Host = "mqtt://x" }, "Host 只需填主機名稱或 IP，例：broker.example.com" },
        { Valid with { Port = 0 }, "Port 需介於 1 到 65535" },
        { Valid with { Port = 65536 }, "Port 需介於 1 到 65535" },
        { Valid with { Host = new string('a', 256) }, "Host 不可超過 255 個字" },
        { Valid with { Username = new string('a', 256) }, "帳號不可超過 255 個字" },
        { Valid with { DefaultTopicPrefix = new string('a', 501) }, "預設 Topic 前綴不可超過 500 個字" },
        { Valid with { DefaultTopicPrefix = "a/#" }, "預設 Topic 前綴不可包含 + # 字元" },
        { Valid with { Username = "" }, "有密碼時請一併填寫帳號" }
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public void Invalid_settings_are_rejected_and_leave_the_broker_unchanged(BrokerInput input, string expected)
    {
        Assert.Equal(expected, Assert.Throws<BrokerValidationException>(() => Broker.Create(input, T0)).Message);

        var b = Broker.Create(Valid, T0);
        Assert.Equal(expected, Assert.Throws<BrokerValidationException>(() => b.Reconfigure(input)).Message);
        Assert.Equal("Line 2", b.Name);
        Assert.Equal("mqtt.example.com", b.Host);
    }

    [Theory]
    [InlineData("user", null, "secret")]  // 不帶密碼：維持原密碼
    [InlineData("user", "", null)]        // 空字串：清除密碼
    [InlineData("user", "new", "new")]
    [InlineData("", null, null)]          // 清空帳號：密碼一併清除
    public void Reconfigure_applies_password_rules(string username, string? password, string? expected)
    {
        var b = Broker.Create(Valid, T0);
        b.Reconfigure(Valid with { Username = username, Password = password });
        Assert.Equal(expected, b.ToDefinition().Password);
    }

    [Fact]
    public void Restore_round_trips_the_saved_definition()
    {
        var saved = Broker.Create(Valid with { UseTls = true, AllowUntrustedCertificate = true }, T0).ToDefinition();
        Assert.True(saved.AllowUntrustedCertificate);
        Assert.Equivalent(saved, Broker.Restore(saved).ToDefinition(), strict: true);
    }

    [Fact]
    public void Certificate_validation_is_on_by_default()
    {
        Assert.False(Broker.Create(Valid with { UseTls = true }, T0).AllowUntrustedCertificate);
    }

    [Fact]
    public void Untrusted_certificate_is_ignored_without_tls()
    {
        var b = Broker.Create(Valid with { UseTls = true, AllowUntrustedCertificate = true }, T0);
        Assert.True(b.AllowUntrustedCertificate);

        b.Reconfigure(Valid with { UseTls = false, AllowUntrustedCertificate = true });
        Assert.False(b.AllowUntrustedCertificate);
    }

    [Fact]
    public void System_broker_cannot_be_reconfigured()
    {
        var b = Broker.FromSettings(new MqttSettings { Host = "h", BaseTopicPrefix = "/a/" });
        Assert.True(b.IsSystem);
        Assert.Equal("a", b.DefaultTopicPrefix);
        Assert.Throws<InvalidOperationException>(() => b.Reconfigure(Valid));
    }

    // ---------- 跨連線的規則（未呼叫 Start，不會實際連線） ----------

    [Fact]
    public void Manager_rejects_duplicate_names_but_allows_keeping_own_name()
    {
        var (manager, store) = NewManager();
        var id = manager.Add(Valid).Broker!.Id;

        Assert.Equal("連線名稱「LINE 2」已存在", manager.Add(Valid with { Name = " LINE 2 " }).Error);
        Assert.Null(manager.Update(id, Valid with { Port = 1884, Password = null }).Error);

        var saved = Assert.Single(store.Saved.Values);
        Assert.Equal(1884, saved.Port);
        Assert.Equal("secret", saved.Password);
    }

    [Fact]
    public void Manager_protects_system_broker_and_brokers_in_use()
    {
        var (manager, store) = NewManager();
        var id = manager.Add(Valid).Broker!.Id;

        Assert.NotNull(manager.Update(MqttBrokerManager.DefaultBrokerId, Valid).Error);
        Assert.NotNull(manager.Remove(MqttBrokerManager.DefaultBrokerId, _ => 0).Error);
        Assert.Contains("還有 2 個設備、電流環、CNC 或 PLC", manager.Remove(id, _ => 2).Error);
        Assert.Null(manager.Remove(id, _ => 0).Error);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public void Broker_cannot_be_selected_while_it_is_being_removed()
    {
        var (manager, _) = NewManager();
        var id = manager.Add(Valid).Broker!.Id;

        // 查詢使用數的期間，其他人不能再選用這個連線；仍在使用而沒刪掉時恢復可用
        Assert.NotNull(manager.Remove(id, _ =>
        {
            Assert.False(manager.IsAvailable(id));
            return 1;
        }).Error);
        Assert.True(manager.IsAvailable(id));

        Assert.Throws<InvalidOperationException>(() => manager.Remove(id, _ => throw new InvalidOperationException()));
        Assert.True(manager.IsAvailable(id));

        Assert.Null(manager.Remove(id, _ => 0).Error);
        Assert.False(manager.IsAvailable(id));
    }

    private static (MqttBrokerManager, MemoryStore<BrokerDefinition>) NewManager()
    {
        var store = new MemoryStore<BrokerDefinition>(b => b.Id);
        var settings = Microsoft.Extensions.Options.Options.Create(new MqttSettings { Host = "localhost" });
        return (new MqttBrokerManager(settings, store, new FakeLifetime(), NullLoggerFactory.Instance), store);
    }

}
