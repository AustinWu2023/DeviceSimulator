using DeviceSimulator.Persistence.Accounts;
using FastEndpoints;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.Accounts;

/// <summary>帳號管理 API 共用：路由 /api/users、Swagger 標籤、只有管理員可以使用</summary>
public sealed class UsersGroup : Group
{
    public UsersGroup()
    {
        Configure("users", ep =>
        {
            ep.Policies(Policies.ManageUsers);
            ep.Description(d => d.WithTags("Users"));
        });
    }
}

/// <param name="Role">Admin 或 Engineer</param>
/// <param name="Enabled">停用後不能登入</param>
/// <param name="MustChangePassword">下次登入必須修改密碼</param>
/// <param name="LockedUntil">連續輸錯密碼時鎖定到什麼時候，沒有鎖定為 null</param>
/// <param name="LastLoginAt">最近一次登入</param>
public sealed record UserResponse(Guid Id, string Username, string DisplayName, UserRole Role, bool Enabled,
    bool MustChangePassword, DateTimeOffset? LockedUntil, DateTimeOffset? LastLoginAt)
{
    public static UserResponse From(UserSnapshot u, DateTimeOffset now) => new(u.Id, u.Username, u.DisplayName, u.Role, u.IsEnabled,
        u.MustChangePassword, u.LockedUntil > now ? u.LockedUntil : null, u.LastLoginAt);
}

/// <param name="Password">系統產生的密碼，只回傳這一次</param>
public sealed record UserPasswordResponse(UserResponse User, string Password);

public sealed class CreateUserRequest
{
    /// <summary>2～50 個英文字母、數字、點、底線或減號，存成小寫，之後不能修改</summary>
    public string? Username { get; set; }
    public string? DisplayName { get; set; }

    /// <summary>Admin 或 Engineer</summary>
    public UserRole Role { get; set; } = UserRole.Engineer;
}

public sealed class UpdateUserRequest
{
    public Guid Id { get; set; }

    /// <summary>不帶則維持原本的</summary>
    public string? DisplayName { get; set; }

    /// <summary>Admin 或 Engineer，不帶則維持原本的。改變後對方要重新登入</summary>
    public UserRole? Role { get; set; }
}

public sealed class UserIdRequest
{
    public Guid Id { get; set; }
}

/// <summary>帳號管理端點的共用流程：把結果轉成回應</summary>
public abstract class UserEndpoint<TRequest, TResponse> : Endpoint<TRequest, TResponse> where TRequest : notnull
{
    protected Guid ActorId => AccountPrincipal.IdOf(User)!.Value;

    protected UserResponse ToResponse(UserSnapshot user) => UserResponse.From(user, Resolve<TimeProvider>().GetUtcNow());

    /// <summary>失敗時送出 404 或 400 並回傳 null</summary>
    protected async Task<UserSnapshot?> SucceededAsync(UserResult result, CancellationToken ct)
    {
        if (result.User is { } user) return user;
        if (result.NotFound)
        {
            await Send.NotFoundAsync(ct);
            return null;
        }
        AddError(result.Error!);
        await Send.ErrorsAsync(400, ct);
        return null;
    }
}

public sealed class ListUsersEndpoint(UserManager users, TimeProvider time) : EndpointWithoutRequest<IReadOnlyList<UserResponse>>
{
    public override void Configure()
    {
        Get("/");
        Group<UsersGroup>();
        Summary(s => s.Summary = "列出所有帳號");
    }

    public override Task HandleAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return Send.OkAsync([.. users.GetAll().Select(u => UserResponse.From(u, now))], ct);
    }
}

public sealed class CreateUserEndpoint(UserManager users) : UserEndpoint<CreateUserRequest, UserPasswordResponse>
{
    public override void Configure()
    {
        Post("/");
        Group<UsersGroup>();
        Summary(s =>
        {
            s.Summary = "新增帳號";
            s.Description = "密碼由系統產生，只回傳這一次。對方首次登入必須修改。";
        });
    }

    public override async Task HandleAsync(CreateUserRequest req, CancellationToken ct)
    {
        var result = await users.AddAsync(req.Username, req.DisplayName, req.Role);
        if (await SucceededAsync(result, ct) is { } user)
            await Send.ResponseAsync(new(ToResponse(user), result.Password!), 201, ct);
    }
}

public sealed class UpdateUserEndpoint(UserManager users) : UserEndpoint<UpdateUserRequest, UserResponse>
{
    public override void Configure()
    {
        Put("/{id:guid}");
        Group<UsersGroup>();
        Description(d => d.ProducesProblemDetails(400).Produces(404));
        Summary(s =>
        {
            s.Summary = "修改名稱與角色";
            s.Description = "最後一個可用的管理員不能改成其他角色（回傳 400）。";
        });
    }

    public override async Task HandleAsync(UpdateUserRequest req, CancellationToken ct)
    {
        if (users.Get(req.Id) is not { } current)
        {
            await Send.NotFoundAsync(ct);
            return;
        }
        var result = await users.UpdateAsync(req.Id, req.DisplayName ?? current.DisplayName, req.Role ?? current.Role);
        if (await SucceededAsync(result, ct) is { } user) await Send.OkAsync(ToResponse(user), ct);
    }
}

public sealed class DeleteUserEndpoint(UserManager users) : UserEndpoint<UserIdRequest, object>
{
    public override void Configure()
    {
        Delete("/{id:guid}");
        Group<UsersGroup>();
        Description(d => d.Produces(204).ProducesProblemDetails(400).Produces(404), clearDefaults: true);
        Summary(s =>
        {
            s.Summary = "刪除帳號";
            s.Description = "不能刪除自己或最後一個可用的管理員（回傳 400）。";
        });
    }

    public override async Task HandleAsync(UserIdRequest req, CancellationToken ct)
    {
        if (await SucceededAsync(await users.RemoveAsync(req.Id, ActorId), ct) is not null) await Send.NoContentAsync(ct);
    }
}

public sealed class ResetUserPasswordEndpoint(UserManager users) : UserEndpoint<UserIdRequest, UserPasswordResponse>
{
    public override void Configure()
    {
        Post("/{id:guid}/reset-password");
        Group<UsersGroup>();
        Description(d => d.Accepts<UserIdRequest>().Produces(404));
        Summary(s =>
        {
            s.Summary = "重設密碼";
            s.Description = "密碼由系統產生，只回傳這一次。對方要重新登入並修改密碼。";
        });
    }

    public override async Task HandleAsync(UserIdRequest req, CancellationToken ct)
    {
        var result = await users.ResetPasswordAsync(req.Id);
        if (await SucceededAsync(result, ct) is { } user) await Send.OkAsync(new(ToResponse(user), result.Password!), ct);
    }
}

/// <summary>啟用、停用與解除鎖定</summary>
public abstract class UserActionEndpoint(string action, string summary) : UserEndpoint<UserIdRequest, UserResponse>
{
    public override void Configure()
    {
        Post($"/{{id:guid}}/{action}");
        Group<UsersGroup>();
        Description(d => d.Accepts<UserIdRequest>().ProducesProblemDetails(400).Produces(404));
        Summary(s => s.Summary = summary);
    }

    protected abstract Task<UserResult> ApplyAsync(Guid id);

    public override async Task HandleAsync(UserIdRequest req, CancellationToken ct)
    {
        if (await SucceededAsync(await ApplyAsync(req.Id), ct) is { } user) await Send.OkAsync(ToResponse(user), ct);
    }
}

public sealed class EnableUserEndpoint(UserManager users) : UserActionEndpoint("enable", "啟用帳號")
{
    protected override Task<UserResult> ApplyAsync(Guid id) => users.SetEnabledAsync(id, enabled: true, ActorId);
}

public sealed class DisableUserEndpoint(UserManager users) : UserActionEndpoint("disable", "停用帳號。不能停用自己或最後一個可用的管理員")
{
    protected override Task<UserResult> ApplyAsync(Guid id) => users.SetEnabledAsync(id, enabled: false, ActorId);
}

public sealed class UnlockUserEndpoint(UserManager users) : UserActionEndpoint("unlock", "解除鎖定，不用等 15 分鐘")
{
    protected override Task<UserResult> ApplyAsync(Guid id) => users.UnlockAsync(id);
}
