using DeviceSimulator.Persistence.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceSimulator.Persistence.Tests;

public sealed class AccountTests : DatabaseTest
{
    private const string Initial = "1234";
    private static readonly Guid Nobody = Guid.NewGuid();

    private async Task<(UserManager Users, ManualTime Time)> StartAsync(params (string, string)[] settings)
    {
        var services = NewServices([("Database:SeedDemoData", "false"), .. settings]);
        await services.InitializeDatabaseAsync();
        return (services.GetRequiredService<UserManager>(), (ManualTime)services.GetRequiredService<TimeProvider>());
    }

    private static UserSnapshot Find(UserManager users, string username) => users.GetAll().Single(u => u.Username == username);

    // ---------- 預設帳號 ----------

    [Fact]
    public async Task First_start_creates_two_accounts_that_must_change_the_password()
    {
        var (users, _) = await StartAsync();

        Assert.Equal([("admin", UserRole.Admin), ("engineer", UserRole.Engineer)], users.GetAll().Select(u => (u.Username, u.Role)));
        Assert.All(users.GetAll(), u => Assert.True(u.MustChangePassword));
        foreach (var name in new[] { "admin", "engineer" }) Assert.NotNull((await users.LoginAsync(name, Initial)).User);
        Assert.Equal(0, Scalar<long>("SELECT count(*) FROM users WHERE password_hash LIKE '%1234%'"));
    }

    [Fact]
    public async Task A_database_already_in_use_also_gets_accounts()
    {
        Scalar<object>("INSERT INTO seed_histories (key, applied_at) VALUES ('demo-v1', now()); SELECT 1");

        var (users, _) = await StartAsync(("Database:SeedDemoData", "true"));

        Assert.Equal(2, users.GetAll().Count);
        Assert.Equal(0, Count("itri_devices")); // 範例設備不會因此再出現
    }

    [Fact]
    public async Task Deleted_accounts_do_not_come_back()
    {
        var (users, _) = await StartAsync();
        await users.RemoveAsync(Find(users, "engineer").Id, Nobody);

        (users, _) = await StartAsync();
        Assert.Equal("admin", Assert.Single(users.GetAll()).Username);
    }

    [Fact]
    public async Task Initial_passwords_can_be_configured()
    {
        var (users, _) = await StartAsync(("Auth:Seed:AdminPassword", "from-settings"));
        Assert.NotNull((await users.LoginAsync("admin", "from-settings")).User);
        Assert.Null((await users.LoginAsync("admin", Initial)).User);
    }

    [Fact]
    public async Task A_forgotten_admin_password_can_be_reset()
    {
        var (users, _) = await StartAsync();
        var admin = Find(users, "admin");
        await users.AddAsync("boss", "Boss", UserRole.Admin);
        await users.SetEnabledAsync(admin.Id, false, Nobody);

        (users, _) = await StartAsync(("Auth:ResetAdminPassword", "reset-me"));

        var user = (await users.LoginAsync("admin", "reset-me")).User;
        Assert.True(user is { IsEnabled: true, MustChangePassword: true, Role: UserRole.Admin });
    }

    // ---------- 登入 ----------

    [Fact]
    public async Task Username_ignores_case_and_spaces()
    {
        var (users, _) = await StartAsync();
        var user = (await users.LoginAsync(" Admin ", Initial)).User!;
        Assert.Equal(T0, user.LastLoginAt);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("nobody")] // 不存在的帳號反應相同，不能用來猜帳號
    public async Task Five_wrong_passwords_lock_the_account_for_15_minutes(string username)
    {
        var (users, time) = await StartAsync();
        for (var i = 0; i < 4; i++) Assert.Equal(UserManager.InvalidCredentials, (await users.LoginAsync(username, "wrong")).Error);
        Assert.Equal(UserManager.TooManyAttempts, (await users.LoginAsync(username, "wrong")).Error);
        Assert.Equal(UserManager.TooManyAttempts, (await users.LoginAsync(username, Initial)).Error);

        time.Advance(15 * 60);
        var after = await users.LoginAsync(username, Initial);
        if (username == "admin") Assert.NotNull(after.User);
        else Assert.Equal(UserManager.InvalidCredentials, after.Error);
    }

    [Fact]
    public async Task Simultaneous_attempts_cannot_exceed_the_limit()
    {
        var (users, _) = await StartAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => users.LoginAsync("admin", "wrong")));
        Assert.Equal(4, results.Count(r => r.Error == UserManager.InvalidCredentials));
        Assert.Equal(T0.AddMinutes(15), Find(users, "admin").LockedUntil);
    }

    [Fact]
    public async Task A_successful_login_clears_the_failures()
    {
        var (users, _) = await StartAsync();
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++) await users.LoginAsync("admin", "wrong");
            Assert.NotNull((await users.LoginAsync("admin", Initial)).User);
        }
    }

    [Fact]
    public async Task Disabled_accounts_look_like_a_wrong_password()
    {
        var (users, _) = await StartAsync();
        await users.SetEnabledAsync(Find(users, "engineer").Id, false, Nobody);
        Assert.Equal(UserManager.InvalidCredentials, (await users.LoginAsync("engineer", Initial)).Error);
    }

    // ---------- 密碼 ----------

    [Fact]
    public async Task Changing_the_password_follows_the_rules()
    {
        var (users, _) = await StartAsync();
        var id = (await users.AddAsync("engineer2", "E", UserRole.Engineer)).User!.Id;
        var password = (await users.ResetPasswordAsync(id)).Password!;

        async Task<string?> Change(string current, string next) => (await users.ChangePasswordAsync(id, current, next)).Error;
        Assert.Contains("8", await Change(password, "1234567"));
        Assert.Contains("帳號", await Change(password, "Engineer2"));
        Assert.Contains("相同", await Change(password, password));
        Assert.Equal("目前的密碼不正確", await Change("wrong", "new-password"));
        Assert.True(users.Get(id)!.MustChangePassword);

        Assert.Null(await Change(password, "new-password"));
        Assert.False(users.Get(id)!.MustChangePassword);
        Assert.NotNull((await users.LoginAsync("engineer2", "new-password")).User);
    }

    [Fact]
    public async Task Changes_that_affect_access_end_existing_sessions()
    {
        var (users, _) = await StartAsync();
        var id = Find(users, "engineer").Id;

        async Task<bool> StaysSignedIn(Func<Task> change)
        {
            var stamp = users.Get(id)!.SecurityStamp;
            await change();
            return users.FindSession(id, stamp) is not null;
        }

        Assert.True(await StaysSignedIn(() => users.UpdateAsync(id, "新名稱", UserRole.Engineer)));
        Assert.False(await StaysSignedIn(() => users.UpdateAsync(id, "新名稱", UserRole.Admin)));
        Assert.False(await StaysSignedIn(() => users.ResetPasswordAsync(id)));
        Assert.False(await StaysSignedIn(() => users.SetEnabledAsync(id, false, Nobody)));
        await users.SetEnabledAsync(id, true, Nobody);
        Assert.False(await StaysSignedIn(() => users.RemoveAsync(id, Nobody)));
    }

    // ---------- 帳號管理 ----------

    [Fact]
    public async Task The_last_usable_admin_is_protected()
    {
        var (users, _) = await StartAsync();
        var admin = Find(users, "admin").Id;
        var disabled = (await users.AddAsync("old-admin", "Old", UserRole.Admin)).User!.Id;
        await users.SetEnabledAsync(disabled, false, Nobody);

        Assert.Contains("最後一個", (await users.SetEnabledAsync(admin, false, Nobody)).Error);
        Assert.Contains("最後一個", (await users.RemoveAsync(admin, Nobody)).Error);
        Assert.Contains("最後一個", (await users.UpdateAsync(admin, "A", UserRole.Engineer)).Error);

        await users.SetEnabledAsync(disabled, true, Nobody);
        Assert.Contains("自己", (await users.RemoveAsync(admin, admin)).Error);
        Assert.Null((await users.UpdateAsync(admin, "A", UserRole.Engineer)).Error);
    }

    [Fact]
    public async Task Two_admins_cannot_be_disabled_at_the_same_time()
    {
        var (users, _) = await StartAsync();
        await users.AddAsync("second", "S", UserRole.Admin);
        var admins = users.GetAll().Where(u => u.Role == UserRole.Admin).ToList();

        var results = await Task.WhenAll(admins.Select(u => users.SetEnabledAsync(u.Id, false, Nobody)));
        Assert.Single(results, r => r.Error is null);
    }

    [Theory]
    [InlineData("admin", "已經存在")]
    [InlineData("ADMIN", "已經存在")]
    [InlineData("a", "2～50")]
    [InlineData("有空 白", "2～50")]
    [InlineData("line2\n", null)] // 前後空白會去掉
    public async Task Usernames_are_checked(string username, string? error)
    {
        var (users, _) = await StartAsync();
        var result = await users.AddAsync(username, "Name", UserRole.Engineer);
        if (error is null) Assert.Equal("line2", result.User!.Username);
        else Assert.Contains(error, result.Error);
    }

    [Fact]
    public async Task Changes_survive_a_restart()
    {
        var (users, _) = await StartAsync();
        var added = await users.AddAsync("line2", "二線", UserRole.Engineer);
        await users.SetEnabledAsync(added.User!.Id, false, Nobody);
        var expected = users.GetAll();

        (users, _) = await StartAsync();
        AssertSame(expected, users.GetAll());
    }

    [Fact]
    public async Task An_unreachable_database_is_reported_and_changes_nothing()
    {
        var (users, _) = await StartAsync();
        var before = users.GetAll();
        Scalar<object>("ALTER TABLE users RENAME TO users_gone; SELECT 1");
        Assert.Contains("資料庫", (await users.LoginAsync("admin", Initial)).Error);
        Scalar<object>("ALTER TABLE users_gone RENAME TO users; SELECT 1");
        AssertSame(before, users.GetAll());
    }
}
