using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace SimulatorWeb.Tests;

/// <summary>三種角色對每個頁面與 API 的權限，對照 docs/authentication-design.md 的表格</summary>
public class PermissionTests : ApiTest
{
    private static readonly string Id = Guid.NewGuid().ToString();

    /// <summary>頁面，以及設備工程師能不能開啟。管理員全部可以，訪客全部不行</summary>
    private static readonly Dictionary<string, bool> Pages = new()
    {
        ["/itri-devices"] = true,
        ["/cncs"] = true,
        ["/plcs"] = true,
        ["/power-analyzers"] = true,
        ["/mqtt-brokers"] = true,
        ["/swagger/index.html"] = true,
        ["/swagger/v1/swagger.json"] = true,
        ["/change-password"] = true,
        ["/production-runs"] = false,
        ["/telemetry"] = false,
        ["/users"] = false
    };

    private static bool EngineerMayUse(string route) =>
        !new[] { "/api/production-runs", "/api/telemetry", "/api/users" }.Any(route.StartsWith);

    [Fact]
    public async Task Each_role_can_open_only_its_pages()
    {
        using var guest = NewClient();
        using var engineer = await SignInAsync("engineer", firstTime: true);

        foreach (var (page, engineerAllowed) in Pages)
        {
            Assert.Equal((page, HttpStatusCode.OK), (page, await StatusOf(Http, page)));

            using var guestResponse = await guest.GetAsync(page);
            Assert.Equal((page, HttpStatusCode.Redirect), (page, guestResponse.StatusCode));
            Assert.Equal($"/login?returnUrl={Uri.EscapeDataString(page)}", guestResponse.Headers.Location!.PathAndQuery);

            using var response = await engineer.GetAsync(page);
            Assert.Equal((page, engineerAllowed ? HttpStatusCode.OK : HttpStatusCode.Redirect), (page, response.StatusCode));
            if (!engineerAllowed) Assert.Equal("/access-denied", response.Headers.Location!.ToString());
        }
        Assert.Contains("沒有權限", WebUtility.HtmlDecode(await engineer.GetStringAsync("/access-denied")));
    }

    [Fact]
    public async Task Each_role_can_call_only_its_apis()
    {
        using var guest = NewClient();
        using var engineer = await SignInAsync("engineer", firstTime: true);

        var routes = ApiEndpoints().ToList();
        Assert.True(routes.Count > 50);
        foreach (var (method, route) in routes.Where(r => r.Route is not ("/api/auth/login" or "/api/auth/logout")))
        {
            Assert.Equal((route, HttpStatusCode.Unauthorized), (route, await StatusOf(guest, route, method)));

            var status = await StatusOf(engineer, route, method);
            if (EngineerMayUse(route)) Assert.True(status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden), route);
            else Assert.Equal((route, HttpStatusCode.Forbidden), (route, status));

            Assert.True(await StatusOf(Http, route, method) is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden), route);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOf(guest, "/api/brokers")); // 舊網址的權限相同
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOf(guest, "/api/unknown"));
    }

    [Fact]
    public void New_apis_and_pages_must_state_who_can_use_them()
    {
        var apis = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => ("/" + e.RoutePattern.RawText!.TrimStart('/')).StartsWith("/api/"))
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null && !HasKnownPolicy(e.Metadata.GetOrderedMetadata<IAuthorizeData>()))
            .Select(e => e.RoutePattern.RawText);
        var pages = typeof(Program).Assembly.GetTypes()
            .Where(t => t.IsDefined(typeof(RouteAttribute), false) && !t.IsDefined(typeof(AllowAnonymousAttribute), false))
            .Where(t => !HasKnownPolicy(t.GetCustomAttributes(false).OfType<IAuthorizeData>()))
            .Select(t => t.Name);

        Assert.Empty(apis);
        Assert.Empty(pages);
    }

    private static bool HasKnownPolicy(IEnumerable<IAuthorizeData> data) =>
        data.Any(a => a.Policy is Accounts.Policies.ManageDevices or Accounts.Policies.ViewHistory
            or Accounts.Policies.ManageUsers or Accounts.Policies.SignedIn);

    [Theory]
    [InlineData("/")]
    [InlineData("/login")]
    [InlineData("/health")]
    [InlineData("/alive")]
    [InlineData("/app.css")]
    [InlineData("/_framework/blazor.web.js")]
    [InlineData("/_blazor/initializers")]
    public async Task Guests_can_reach_what_the_dashboard_needs(string url)
    {
        using var guest = NewClient();
        Assert.Equal(HttpStatusCode.OK, await StatusOf(guest, url));
    }

    [Fact]
    public async Task Guests_can_open_the_live_connection()
    {
        using var guest = NewClient();
        Assert.Equal(HttpStatusCode.OK, await StatusOf(guest, "/_blazor/negotiate?negotiateVersion=1", HttpMethod.Post));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/?tab=cncs")]
    [InlineData("/?tab=plcs")]
    [InlineData("/?tab=power-analyzers")]
    public async Task Guest_dashboard_hides_links_and_broker_addresses(string url)
    {
        await Post("/api/mqtt-brokers", 201, new { name = "Line 2", host = "secret-host", port = 1883 });
        using var guest = NewClient();

        foreach (var withDevices in new[] { false, true })
        {
            if (withDevices)
            {
                await Post("/api/devices", 201, new { name = "machine-1" });
                await Post("/api/plcs", 201, new { name = "machine-1", category = "S7" });
                await Post("/api/plcs", 201, new { name = "machine-1-cnc", category = "Fanuc" });
                await Post("/api/power-analyzers", 201, new { name = "machine-1" });
            }
            var html = await guest.GetStringAsync(url);
            foreach (var hidden in new[] { "secret-host", "127.0.0.1", "mqtt-brokers", "swagger", "itri-devices", "href=\"plcs", "href=\"power-analyzers", "production-runs", "href=\"users" })
                Assert.DoesNotContain(hidden, html);
            Assert.Contains("href=\"login?returnUrl=", html);
            if (withDevices) Assert.Contains("machine-1", html);
            Assert.Contains("secret-host", await Http.GetStringAsync(url));
        }
    }

    [Fact]
    public async Task Menu_lists_only_what_the_role_can_use()
    {
        using var engineer = await SignInAsync("engineer", firstTime: true);
        var html = WebUtility.HtmlDecode(await engineer.GetStringAsync("/"));
        Assert.Contains("href=\"mqtt-brokers\"", html);
        Assert.Contains("設備工程師", html);
        foreach (var hidden in new[] { "production-runs", "telemetry", "href=\"users\"", "nav-history" }) Assert.DoesNotContain(hidden, html);

        html = WebUtility.HtmlDecode(await Http.GetStringAsync("/"));
        foreach (var shown in new[] { "production-runs", "telemetry", "href=\"users\"", "系統管理員" }) Assert.Contains(shown, html);
    }

    private IEnumerable<(HttpMethod Method, string Route)> ApiEndpoints() =>
        from endpoint in Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        let route = "/" + endpoint.RoutePattern.RawText!.TrimStart('/')
        where route.StartsWith("/api/")
        from method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
        select (HttpMethod.Parse(method), System.Text.RegularExpressions.Regex.Replace(route, "{[^}]+}", Id));

    private static async Task<HttpStatusCode> StatusOf(HttpClient http, string url, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, url);
        if (request.Method == HttpMethod.Post || request.Method == HttpMethod.Put) request.Content = JsonContent.Create(new { });
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }
}
