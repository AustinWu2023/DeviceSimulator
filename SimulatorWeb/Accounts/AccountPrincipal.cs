using System.Security.Claims;
using DeviceSimulator.Persistence.Accounts;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace SimulatorWeb.Accounts;

/// <summary>帳號與登入身分（Claims）之間的轉換</summary>
public static class AccountPrincipal
{
    private const string StampClaim = "security_stamp";
    private const string MustChangeClaim = "must_change_password";

    public static ClaimsPrincipal Create(UserSnapshot user)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.DisplayName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(StampClaim, user.SecurityStamp.ToString())
        ];
        if (user.MustChangePassword) claims.Add(new(MustChangeClaim, "true"));
        return new(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    public static bool MustChangePassword(ClaimsPrincipal principal) => principal.HasClaim(MustChangeClaim, "true");

    public static Guid? IdOf(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>登入對應的帳號，已失效時回傳 null</summary>
    public static UserSnapshot? FindUser(this UserManager users, ClaimsPrincipal principal) =>
        IdOf(principal) is { } id && Guid.TryParse(principal.FindFirstValue(StampClaim), out var stamp)
            ? users.FindSession(id, stamp)
            : null;

    public static string ToText(this UserRole role) => role switch
    {
        UserRole.Admin => "管理員",
        UserRole.Engineer => "設備工程師",
        _ => role.ToString()
    };
}
