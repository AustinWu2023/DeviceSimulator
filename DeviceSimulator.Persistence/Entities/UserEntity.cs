using DeviceSimulator.Persistence.Accounts;

namespace DeviceSimulator.Persistence.Entities;

/// <summary>可以登入的帳號。訪客不用登入，沒有帳號</summary>
public sealed class UserEntity : BaseEntity
{
    /// <summary>連續輸錯幾次就鎖定</summary>
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    private UserEntity() { }
    private UserEntity(Guid id, DateTimeOffset createdAt) : base(id, createdAt) { }

    /// <summary>登入帳號，一律小寫，建立後不能修改</summary>
    public string Username { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public string PasswordHash { get; private set; } = "";
    public UserRole Role { get; private set; }
    public bool IsEnabled { get; private set; } = true;
    public bool MustChangePassword { get; private set; }
    public int FailedLoginCount { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }

    /// <summary>換新後，先前的登入全部失效</summary>
    public Guid SecurityStamp { get; private set; } = Guid.NewGuid();

    public static UserEntity Create(string username, string displayName, UserRole role, DateTimeOffset now) =>
        new(Guid.NewGuid(), now) { Username = username, DisplayName = displayName, Role = role };

    public bool IsLocked(DateTimeOffset now) => LockedUntil > now;

    public void Rename(string displayName) => DisplayName = displayName;

    public void ChangeRole(UserRole role)
    {
        if (Role == role) return;
        Role = role;
        InvalidateSessions();
    }

    /// <param name="mustChange">由別人設定的密碼，本人登入後必須修改</param>
    public void SetPassword(string passwordHash, bool mustChange)
    {
        PasswordHash = passwordHash;
        MustChangePassword = mustChange;
        Unlock();
        InvalidateSessions();
    }

    /// <summary>雜湊方式更新時重新計算，密碼沒有改變，不影響已登入的畫面</summary>
    public void RefreshPasswordHash(string passwordHash) => PasswordHash = passwordHash;

    public void Enable() => IsEnabled = true;

    public void Disable()
    {
        IsEnabled = false;
        InvalidateSessions();
    }

    public void Unlock()
    {
        FailedLoginCount = 0;
        LockedUntil = null;
    }

    public void RecordLogin(DateTimeOffset now)
    {
        Unlock();
        LastLoginAt = now.ToUniversalTime();
    }

    public void RecordFailedLogin(DateTimeOffset now)
    {
        FailedLoginCount++;
        if (FailedLoginCount < MaxFailedLogins) return;
        FailedLoginCount = 0;
        LockedUntil = (now + LockDuration).ToUniversalTime();
    }

    private void InvalidateSessions() => SecurityStamp = Guid.NewGuid();
}
