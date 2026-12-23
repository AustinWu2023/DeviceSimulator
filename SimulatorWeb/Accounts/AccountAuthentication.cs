using System.Security.Claims;
using DeviceSimulator.Persistence.Accounts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Components.Server;

namespace SimulatorWeb.Accounts;

/// <summary>Cookie 登入的設定</summary>
public static class AccountAuthentication
{
    public const string LoginPath = "/login";
    public const string ChangePasswordPath = "/change-password";
    public const string AccessDeniedPath = "/access-denied";
    public const string ReturnUrlParameter = "returnUrl";

    /// <summary>沒有勾「記住我」時，閒置多久要重新登入</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(8);
    private static readonly TimeSpan RememberDuration = TimeSpan.FromDays(30);

    public static IServiceCollection AddAccountAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = "DeviceSimulator.Auth";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax; // 其他網站不能用它送出新增或刪除
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // 目前使用 HTTP，改用 HTTPS 後改成 Always
            o.ExpireTimeSpan = IdleTimeout;
            o.SlidingExpiration = true;
            o.LoginPath = LoginPath;
            o.AccessDeniedPath = AccessDeniedPath;
            o.ReturnUrlParameter = ReturnUrlParameter;
            o.Events.OnValidatePrincipal = ValidateAsync;
            o.Events.OnRedirectToLogin = context => RedirectOrStatus(context, StatusCodes.Status401Unauthorized, context.RedirectUri);
            o.Events.OnRedirectToAccessDenied = context => RedirectOrStatus(context, StatusCodes.Status403Forbidden,
                AccountPrincipal.MustChangePassword(context.HttpContext.User)
                    ? ChangePasswordUrl(context.Request.Path + context.Request.QueryString)
                    : AccessDeniedPath);
        });
        services.AddAuthorization(Policies.Configure);
        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, AccountStateProvider>();
        return services;
    }

    public static Task SignInAsync(this HttpContext http, UserSnapshot user, bool remember) =>
        http.SignInAsync(AccountPrincipal.Create(user), new AuthenticationProperties
        {
            IsPersistent = remember,
            ExpiresUtc = remember ? http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() + RememberDuration : null
        });

    /// <summary>改密碼後換成新的 Cookie，維持原本「記住我」的選擇</summary>
    public static async Task RenewSignInAsync(this HttpContext http, UserSnapshot user) =>
        await http.SignInAsync(user, (await http.AuthenticateAsync()).Properties?.IsPersistent == true);

    public static string LoginUrl(string returnUrl) => $"{LoginPath}?{ReturnUrlParameter}={Uri.EscapeDataString(returnUrl)}";

    public static string ChangePasswordUrl(string returnUrl) => $"{ChangePasswordPath}?{ReturnUrlParameter}={Uri.EscapeDataString(returnUrl)}";

    /// <summary>登入後要回到的頁面。只接受本站的路徑，避免被導到其他網站</summary>
    public static string LocalUrl(string? url) =>
        url is ['/', ..] && url is not ['/', '/' or '\\', ..] && !url.Any(char.IsControl) ? url : "/";

    /// <summary>畫面的程式檔與即時更新連線不用登入，頁面仍依各自的權限</summary>
    public static void AllowFrameworkFiles(this RazorComponentsEndpointConventionBuilder builder) => builder.Add(endpoint =>
    {
        if (!endpoint.Metadata.OfType<ComponentTypeMetadata>().Any()) endpoint.Metadata.Add(new AllowAnonymousAttribute());
    });

    // API 回傳狀態碼，不轉到登入頁
    private static Task RedirectOrStatus(RedirectContext<CookieAuthenticationOptions> context, int status, string redirectUri)
    {
        if (context.Request.Path.StartsWithSegments("/api")) context.Response.StatusCode = status;
        else context.Response.Redirect(redirectUri);
        return Task.CompletedTask;
    }

    /// <summary>每次請求都檢查帳號，停用、改角色或改密碼後立即失效</summary>
    private static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var users = context.HttpContext.RequestServices.GetRequiredService<UserManager>();
        if (context.Principal is not { } principal || users.FindUser(principal) is not { } user)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
        }
        else if (principal.FindFirstValue(ClaimTypes.Name) != user.DisplayName)
        {
            context.ReplacePrincipal(AccountPrincipal.Create(user));
            context.ShouldRenew = true;
        }
    }
}

/// <summary>已開啟的畫面不會再送出請求，所以定時檢查登入是否仍有效</summary>
internal sealed class AccountStateProvider(ILoggerFactory loggers, UserManager users) : RevalidatingServerAuthenticationStateProvider(loggers)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState state, CancellationToken ct) =>
        Task.FromResult(users.FindUser(state.User) is not null);
}
