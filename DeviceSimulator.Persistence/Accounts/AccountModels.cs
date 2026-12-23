using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DeviceSimulator.Persistence.Entities;

namespace DeviceSimulator.Persistence.Accounts;

/// <summary>帳號的角色。資料庫存的是文字，改名時要在 Migration 更新既有資料</summary>
public enum UserRole { Admin, Engineer }

/// <summary>對應設定檔的 Auth 區段</summary>
public sealed class AccountOptions
{
    public SeedOptions Seed { get; set; } = new();

    /// <summary>忘記管理員密碼時使用：每次啟動都把 admin 重設成這個密碼，完成後要移除</summary>
    public string? ResetAdminPassword { get; set; }

    /// <summary>第一次啟動時建立的帳號的初始密碼，首次登入必須修改</summary>
    public sealed class SeedOptions
    {
        public string AdminPassword { get; set; } = "1234";
        public string EngineerPassword { get; set; } = "1234";
    }
}

/// <summary>帳號目前的內容，不含密碼</summary>
public sealed record UserSnapshot(
    Guid Id, string Username, string DisplayName, UserRole Role, bool IsEnabled, bool MustChangePassword,
    DateTimeOffset? LockedUntil, DateTimeOffset? LastLoginAt, Guid SecurityStamp)
{
    internal static UserSnapshot From(UserEntity u) => new(
        u.Id, u.Username, u.DisplayName, u.Role, u.IsEnabled, u.MustChangePassword, u.LockedUntil, u.LastLoginAt, u.SecurityStamp);
}

/// <summary>帳號異動的結果</summary>
/// <param name="Password">系統產生的新密碼，只在新增與重設時有值，之後無法再取得</param>
public sealed record UserResult(UserSnapshot? User, string? Error = null, bool NotFound = false, string? Password = null);

/// <summary>帳號與密碼的規則</summary>
public static partial class AccountRules
{
    public const int MaxNameLength = 50;
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;

    // 排除容易看錯的字元（0 O 1 l I）
    private const string PasswordCharacters = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._-]{1,49}\z")]
    private static partial Regex UsernamePattern();

    public static string NormalizeUsername(string? username) => (username ?? "").Trim().ToLowerInvariant();

    public static string? GetUsernameError(string username) =>
        UsernamePattern().IsMatch(username) ? null : "帳號須為 2～50 個英文字母、數字、點、底線或減號，開頭必須是字母或數字";

    public static string? GetDisplayNameError(string displayName) =>
        displayName.Length is 0 or > MaxNameLength ? $"請輸入名稱，最多 {MaxNameLength} 個字" : null;

    public static string? GetPasswordError(string? password, string username) =>
        password is null || password.Length < MinPasswordLength ? $"新密碼至少要 {MinPasswordLength} 個字元"
        : password.Length > MaxPasswordLength ? $"新密碼最多 {MaxPasswordLength} 個字元"
        : string.Equals(password, username, StringComparison.OrdinalIgnoreCase) ? "新密碼不能和帳號相同"
        : null;

    public static string GeneratePassword() => RandomNumberGenerator.GetString(PasswordCharacters, 12);
}
