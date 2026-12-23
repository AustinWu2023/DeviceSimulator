using DeviceSimulator.Persistence.Accounts;
using Microsoft.AspNetCore.Authorization;

namespace SimulatorWeb.Accounts;

/// <summary>
/// 權限規則，頁面、API 與選單共用。戰情看板免登入，不需要規則。
/// 初始密碼還沒改的人只能修改密碼，其他規則都不通過。
/// </summary>
public static class Policies
{
    /// <summary>設備、MQTT 連線與 API 文件</summary>
    public const string ManageDevices = nameof(ManageDevices);

    /// <summary>生產紀錄與數據趨勢</summary>
    public const string ViewHistory = nameof(ViewHistory);

    /// <summary>帳號管理</summary>
    public const string ManageUsers = nameof(ManageUsers);

    /// <summary>已登入即可，包含還沒修改初始密碼的人</summary>
    public const string SignedIn = nameof(SignedIn);

    public static void Configure(AuthorizationOptions options)
    {
        options.AddPolicy(SignedIn, p => p.RequireAuthenticatedUser());
        AddRoles(ManageDevices, UserRole.Admin, UserRole.Engineer);
        AddRoles(ViewHistory, UserRole.Admin);
        AddRoles(ManageUsers, UserRole.Admin);

        // 沒有設定權限的網址也要登入，忘記設定時不會變成公開
        options.FallbackPolicy = options.GetPolicy(ManageDevices);

        void AddRoles(string name, params UserRole[] roles) => options.AddPolicy(name, p => p
            .RequireAuthenticatedUser()
            .RequireRole(roles.Select(r => r.ToString()))
            .RequireAssertion(context => !AccountPrincipal.MustChangePassword(context.User)));
    }
}
