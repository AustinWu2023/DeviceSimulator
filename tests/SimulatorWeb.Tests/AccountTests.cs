using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Tests;

public class AccountTests : ApiTest
{
    // ---------- 登入頁 ----------

    /// <summary>和瀏覽器相同：先開啟頁面取得防偽權杖，再送出表單</summary>
    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient http, string url, string form, params (string, string)[] fields)
    {
        var html = await http.GetStringAsync(url);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await http.PostAsync(url, new FormUrlEncodedContent(
            fields.Append(("__RequestVerificationToken", token)).Append(("_handler", form)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))));
    }

    private static Task<HttpResponseMessage> SubmitLoginAsync(HttpClient http, string password, string returnUrl = "/", bool remember = false) =>
        SubmitAsync(http, $"/login?returnUrl={Uri.EscapeDataString(returnUrl)}", "login",
            [("Form.Username", "engineer"), ("Form.Password", password), .. remember ? [("Form.Remember", "true")] : Array.Empty<(string, string)>()]);

    private static string LocationOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.PathAndQuery : location.ToString();
    }

    [Fact]
    public async Task First_login_must_change_the_password_before_anything_else()
    {
        using var http = NewClient();
        using var login = await SubmitLoginAsync(http, InitialPassword, "/itri-devices");
        var changeUrl = LocationOf(login);
        Assert.Equal("/change-password?returnUrl=%2Fitri-devices", changeUrl);

        using (var page = await http.GetAsync("/itri-devices")) Assert.Equal(changeUrl, LocationOf(page));
        using (var api = await http.GetAsync("/api/devices")) Assert.Equal(HttpStatusCode.Forbidden, api.StatusCode);
        Assert.True((await http.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("mustChangePassword").GetBoolean());

        using (var mismatch = await SubmitAsync(http, changeUrl, "change-password",
            ("Form.Current", InitialPassword), ("Form.New", Password), ("Form.Confirm", "other")))
            Assert.Contains("兩次輸入的新密碼不同", WebUtility.HtmlDecode(await mismatch.Content.ReadAsStringAsync()));

        using var changed = await SubmitAsync(http, changeUrl, "change-password",
            ("Form.Current", InitialPassword), ("Form.New", Password), ("Form.Confirm", Password));
        Assert.Equal("/itri-devices", LocationOf(changed));
        using var after = await http.GetAsync("/itri-devices");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task Login_page_explains_failures_without_revealing_accounts()
    {
        using var http = NewClient();
        using var response = await SubmitLoginAsync(http, "wrong");
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("帳號或密碼不正確", html);
        Assert.DoesNotContain("wrong", html);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Remember_me_keeps_the_cookie_for_30_days()
    {
        (await SignInAsync("engineer", firstTime: true)).Dispose();
        foreach (var remember in new[] { false, true })
        {
            using var http = NewClient();
            using var response = await SubmitLoginAsync(http, Password, remember: remember);
            var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("DeviceSimulator.Auth="));
            Assert.Contains("httponly", cookie);
            Assert.Contains("samesite=lax", cookie);
            Assert.Equal(remember, cookie.Contains("expires=Sat, 31 Jan 2026"));
        }
    }

    [Theory]
    [InlineData("/itri-devices", "/itri-devices")]
    [InlineData("/?tab=plcs", "/?tab=plcs")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("/\t/evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    public void Only_local_return_urls_are_accepted(string? url, string expected) =>
        Assert.Equal(expected, AccountAuthentication.LocalUrl(url));

    [Fact]
    public async Task Logging_out_returns_to_the_dashboard()
    {
        using var logout = await Http.PostAsync("/logout", null);
        Assert.Equal("/", LocationOf(logout));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Http.GetAsync("/api/devices")).StatusCode);
    }

    // ---------- 登入的有效期間 ----------

    [Fact]
    public async Task Sessions_expire_after_8_idle_hours()
    {
        for (var i = 0; i < 3; i++)
        {
            Advance(5 * 3600); // 使用中會延長
            await GetJson("/api/devices");
        }
        Advance(8 * 3600 + 1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Http.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Disabled_accounts_lose_access_immediately()
    {
        using var engineer = await SignInAsync("engineer", firstTime: true);
        Assert.Equal(HttpStatusCode.OK, (await engineer.GetAsync("/api/devices")).StatusCode);

        await Post($"/api/users/{await IdOf("engineer")}/disable", 200);
        Assert.Equal(HttpStatusCode.Unauthorized, (await engineer.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_signs_out_other_browsers_only()
    {
        using var first = await SignInAsync("engineer", firstTime: true);
        using var second = await SignInAsync("engineer");
        using var change = await first.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = Password, newPassword = "another-password" });

        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/devices")).StatusCode);
    }

    // ---------- 帳號管理 API ----------

    private async Task<string> IdOf(string username) =>
        Text((await GetJson("/api/users")).EnumerateArray().Single(u => Text(u, "username") == username), "id")!;

    [Fact]
    public async Task Admins_manage_accounts()
    {
        var created = await Post("/api/users", 201, new { username = "Line2", displayName = "二線工程師" });
        var user = created.GetProperty("user");
        Assert.Equal(("line2", "Engineer"), (Text(user, "username"), Text(user, "role")));
        var url = $"/api/users/{Text(user, "id")}";

        using var http = NewClient();
        using (var login = await LoginAsync(http, "line2", Text(created, "password")!)) Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        for (var i = 0; i < 5; i++) (await LoginAsync(http, "line2", "wrong")).Dispose();
        var locked = (await GetJson("/api/users")).EnumerateArray().Single(u => Text(u, "username") == "line2");
        Assert.NotEqual(JsonValueKind.Null, locked.GetProperty("lockedUntil").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await Post($"{url}/unlock", 200)).GetProperty("lockedUntil").ValueKind);

        Assert.Equal("Admin", Text(await Send(HttpMethod.Put, url, 200, new { role = "Admin" }), "role"));
        Assert.NotEqual(Text(created, "password"), Text(await Post($"{url}/reset-password", 200), "password"));
        Assert.False((await Post($"{url}/disable", 200)).GetProperty("enabled").GetBoolean());
        Assert.True((await Post($"{url}/enable", 200)).GetProperty("enabled").GetBoolean());
        await Send(HttpMethod.Delete, url, 204);
        await Send(HttpMethod.Delete, url, 404);
    }

    [Fact]
    public async Task Admins_cannot_lock_themselves_out()
    {
        var url = $"/api/users/{await IdOf("admin")}";
        await Send(HttpMethod.Delete, url, 400);
        await Post($"{url}/disable", 400);
        await Send(HttpMethod.Put, url, 400, new { role = "Engineer" });
        await Post("/api/users", 400, new { username = "admin", displayName = "重複" });
    }

    [Fact]
    public async Task Passwords_are_never_listed()
    {
        var user = (await GetJson("/api/users"))[0];
        Assert.Equal(["displayName", "enabled", "id", "lastLoginAt", "lockedUntil", "mustChangePassword", "role", "username"],
            user.EnumerateObject().Select(p => p.Name).Order());
    }
}
