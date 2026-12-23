using DeviceSimulator.Persistence.Accounts;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.Accounts;

/// <summary>登入 API 共用：路由 /api/auth、Swagger 標籤。登入不需權限，其他已登入即可</summary>
public sealed class AuthGroup : Group
{
    public AuthGroup() => Configure("auth", ep => ep.Description(d => d.WithTags("Auth")));
}

public sealed class LoginRequest
{
    public string? Username { get; set; }
    public string? Password { get; set; }

    /// <summary>true 保留 30 天，false 閒置 8 小時後失效</summary>
    public bool Remember { get; set; }
}

/// <param name="Role">Admin 或 Engineer</param>
/// <param name="MustChangePassword">true 時必須先呼叫 /api/auth/change-password，其他 API 都會回 403</param>
public sealed record CurrentUserResponse(string Username, string DisplayName, UserRole Role, bool MustChangePassword)
{
    public static CurrentUserResponse From(UserSnapshot u) => new(u.Username, u.DisplayName, u.Role, u.MustChangePassword);
}

public sealed class LoginEndpoint(UserManager users) : Endpoint<LoginRequest, CurrentUserResponse>
{
    public override void Configure()
    {
        Post("/login");
        Group<AuthGroup>();
        AllowAnonymous();
        Description(d => d.ProducesProblemDetails(401));
        Summary(s =>
        {
            s.Summary = "登入";
            s.Description = "成功時以 Cookie 保存登入，之後的請求要帶上。帳號或密碼不正確、嘗試次數過多時回傳 401。";
        });
    }

    public override async Task HandleAsync(LoginRequest req, CancellationToken ct)
    {
        var result = await users.LoginAsync(req.Username, req.Password);
        if (result.User is not { } user)
        {
            AddError(result.Error!);
            await Send.ErrorsAsync(401, ct);
            return;
        }
        await HttpContext.SignInAsync(user, req.Remember);
        await Send.OkAsync(CurrentUserResponse.From(user), ct);
    }
}

public sealed class LogoutEndpoint : EndpointWithoutRequest
{
    public override void Configure()
    {
        Post("/logout");
        Group<AuthGroup>();
        Policies(SimulatorWeb.Accounts.Policies.SignedIn);
        Summary(s => s.Summary = "登出");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await HttpContext.SignOutAsync();
        await Send.NoContentAsync(ct);
    }
}

public sealed class CurrentUserEndpoint(UserManager users) : EndpointWithoutRequest<CurrentUserResponse>
{
    public override void Configure()
    {
        Get("/me");
        Group<AuthGroup>();
        Policies(SimulatorWeb.Accounts.Policies.SignedIn);
        Summary(s => s.Summary = "目前登入的帳號");
    }

    public override Task HandleAsync(CancellationToken ct) => users.FindUser(User) is { } user
        ? Send.OkAsync(CurrentUserResponse.From(user), ct)
        : Send.UnauthorizedAsync(ct);
}

public sealed class ChangePasswordRequest
{
    public string? CurrentPassword { get; set; }

    /// <summary>至少 8 個字元，不能和帳號或目前的密碼相同</summary>
    public string? NewPassword { get; set; }
}

public sealed class ChangePasswordEndpoint(UserManager users) : Endpoint<ChangePasswordRequest>
{
    public override void Configure()
    {
        Post("/change-password");
        Group<AuthGroup>();
        Policies(SimulatorWeb.Accounts.Policies.SignedIn);
        Description(d => d.ProducesProblemDetails(400));
        Summary(s =>
        {
            s.Summary = "修改自己的密碼";
            s.Description = "完成後其他裝置要重新登入，這次的登入仍有效。";
        });
    }

    public override async Task HandleAsync(ChangePasswordRequest req, CancellationToken ct)
    {
        var result = await users.ChangePasswordAsync(AccountPrincipal.IdOf(User)!.Value, req.CurrentPassword, req.NewPassword);
        if (result.User is not { } user)
        {
            AddError(result.Error ?? "帳號已被刪除");
            await Send.ErrorsAsync(400, ct);
            return;
        }
        await HttpContext.RenewSignInAsync(user);
        await Send.NoContentAsync(ct);
    }
}
