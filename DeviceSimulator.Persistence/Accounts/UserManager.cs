using System.Data.Common;
using DeviceSimulator.Persistence.Entities;
using Microsoft.AspNetCore.Identity;

namespace DeviceSimulator.Persistence.Accounts;

/// <summary>
/// 登入與帳號管理。資料庫存檔成功後才更新記憶體中的副本；檢查登入是否仍有效時只讀副本，
/// 資料庫斷線時已登入的人仍可使用。只能單一實例執行，和設備相同。
/// </summary>
public sealed class UserManager(
    IDbContextFactory<SimulatorDbContext> factory, IPasswordHasher<UserEntity> hasher, TimeProvider time, ILogger<UserManager> logger)
{
    public const string InvalidCredentials = "帳號或密碼不正確";
    public const string TooManyAttempts = "嘗試次數過多，請稍後再試";
    private const int MaxDecoys = 1000;

    // 一次處理一個：同時送出多次登入不能繞過次數限制，也不能同時停用最後兩個管理員
    private readonly SemaphoreSlim _gate = new(1, 1);

    // 不存在的帳號也計算失敗次數並驗證假的密碼，回應的內容與時間都看不出帳號是否存在
    private readonly Dictionary<string, UserEntity> _decoys = [];
    private volatile IReadOnlyDictionary<Guid, UserSnapshot> _users = new Dictionary<Guid, UserSnapshot>();
    private string? _decoyHash;

    /// <summary>啟動時載入，必須在接受請求前完成</summary>
    internal async Task LoadAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        _users = (await db.Users.AsNoTracking().ToListAsync(ct)).ToDictionary(u => u.Id, UserSnapshot.From);
    }

    public IReadOnlyList<UserSnapshot> GetAll() => [.. _users.Values.OrderBy(u => u.Role).ThenBy(u => u.Username, StringComparer.Ordinal)];

    public UserSnapshot? Get(Guid id) => _users.GetValueOrDefault(id);

    /// <summary>登入是否仍有效。停用、改角色或改密碼後回傳 null</summary>
    public UserSnapshot? FindSession(Guid id, Guid securityStamp) =>
        Get(id) is { IsEnabled: true } user && user.SecurityStamp == securityStamp ? user : null;

    // ---------- 登入 ----------

    /// <summary>檢查帳號與密碼。失敗時不說明是帳號還是密碼錯誤</summary>
    public async Task<UserResult> LoginAsync(string? username, string? password)
    {
        var name = AccountRules.NormalizeUsername(username);
        return await RunAsync(async db =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == name);
            var result = await VerifyAsync(db, user ?? DecoyFor(name), password);
            if (result.User is not null) logger.LogInformation("[Auth] {Username} 已登入", user!.Username);
            // 帳號欄可能誤填成密碼，不存在的帳號不寫進日誌
            else logger.LogWarning("[Auth] {Username} 登入失敗：{Error}", user?.Username ?? "（不存在的帳號）", result.Error);
            return result;
        });
    }

    /// <summary>修改自己的密碼</summary>
    public Task<UserResult> ChangePasswordAsync(Guid id, string? currentPassword, string? newPassword) => ChangeAsync(id, async (db, user) =>
    {
        if ((await VerifyAsync(db, user, currentPassword)).Error is { } error)
            return error == InvalidCredentials ? "目前的密碼不正確" : error;
        if (AccountRules.GetPasswordError(newPassword, user.Username) is { } invalid) return invalid;
        if (newPassword == currentPassword) return "新密碼不能和目前的密碼相同";
        user.SetPassword(hasher.HashPassword(user, newPassword!), mustChange: false);
        return null;
    }, "修改密碼");

    /// <summary>驗證密碼並存檔結果。停用的帳號視為密碼錯誤</summary>
    private async Task<UserResult> VerifyAsync(SimulatorDbContext db, UserEntity user, string? password)
    {
        var now = time.GetUtcNow();
        if (user.IsLocked(now)) return new(null, TooManyAttempts);

        var valid = password?.Length <= AccountRules.MaxPasswordLength
            ? hasher.VerifyHashedPassword(user, user.PasswordHash, password)
            : PasswordVerificationResult.Failed;
        if (valid is PasswordVerificationResult.Failed || !user.IsEnabled)
        {
            user.RecordFailedLogin(now);
            await SaveAsync(db);
            return new(null, user.IsLocked(now) ? TooManyAttempts : InvalidCredentials);
        }

        if (valid is PasswordVerificationResult.SuccessRehashNeeded) user.RefreshPasswordHash(hasher.HashPassword(user, password!));
        user.RecordLogin(now);
        await SaveAsync(db);
        return new(UserSnapshot.From(user));
    }

    private UserEntity DecoyFor(string username)
    {
        if (_decoys.TryGetValue(username, out var decoy)) return decoy;
        if (_decoys.Count >= MaxDecoys) _decoys.Clear();
        decoy = UserEntity.Create("", "", UserRole.Engineer, time.GetUtcNow());
        decoy.SetPassword(_decoyHash ??= hasher.HashPassword(decoy, AccountRules.GeneratePassword()), mustChange: false);
        decoy.Disable();
        return _decoys[username] = decoy;
    }

    // ---------- 帳號管理 ----------

    /// <summary>新增帳號並產生密碼，本人首次登入必須修改</summary>
    public Task<UserResult> AddAsync(string? username, string? displayName, UserRole role)
    {
        var name = AccountRules.NormalizeUsername(username);
        var display = (displayName ?? "").Trim();
        return RunAsync(async db =>
        {
            if ((AccountRules.GetUsernameError(name) ?? AccountRules.GetDisplayNameError(display) ?? RoleError(role)) is { } error)
                return new UserResult(null, error);
            if (await db.Users.AnyAsync(u => u.Username == name)) return new(null, $"帳號「{name}」已經存在");

            var user = UserEntity.Create(name, display, role, time.GetUtcNow());
            var password = AccountRules.GeneratePassword();
            user.SetPassword(hasher.HashPassword(user, password), mustChange: true);
            db.Users.Add(user);
            await SaveAsync(db);
            logger.LogInformation("[Auth] 新增帳號 {Username}（{Role}）", name, role);
            return new(UserSnapshot.From(user), Password: password);
        });
    }

    public Task<UserResult> UpdateAsync(Guid id, string? displayName, UserRole role) => ChangeAsync(id, async (db, user) =>
    {
        var display = (displayName ?? "").Trim();
        if ((AccountRules.GetDisplayNameError(display) ?? RoleError(role)) is { } error) return error;
        if (role != UserRole.Admin && await IsLastAdminAsync(db, user)) return "這是最後一個可用的管理員，不能改成其他角色";
        user.Rename(display);
        user.ChangeRole(role);
        return null;
    }, "修改帳號");

    /// <summary>產生新密碼，本人下次登入必須修改</summary>
    public async Task<UserResult> ResetPasswordAsync(Guid id)
    {
        var password = AccountRules.GeneratePassword();
        var result = await ChangeAsync(id, (_, user) =>
        {
            user.SetPassword(hasher.HashPassword(user, password), mustChange: true);
            return Task.FromResult<string?>(null);
        }, "重設密碼");
        return result.User is null ? result : result with { Password = password };
    }

    public Task<UserResult> SetEnabledAsync(Guid id, bool enabled, Guid actorId) => ChangeAsync(id, async (db, user) =>
    {
        if (enabled)
        {
            user.Enable();
            return null;
        }
        if (id == actorId) return "不能停用自己的帳號";
        if (await IsLastAdminAsync(db, user)) return "這是最後一個可用的管理員，不能停用";
        user.Disable();
        return null;
    }, enabled ? "啟用帳號" : "停用帳號");

    public Task<UserResult> UnlockAsync(Guid id) => ChangeAsync(id, (_, user) =>
    {
        user.Unlock();
        return Task.FromResult<string?>(null);
    }, "解除鎖定");

    public Task<UserResult> RemoveAsync(Guid id, Guid actorId) => ChangeAsync(id, async (db, user) =>
    {
        if (id == actorId) return "不能刪除自己的帳號";
        if (await IsLastAdminAsync(db, user)) return "這是最後一個可用的管理員，不能刪除";
        db.Users.Remove(user);
        return null;
    }, "刪除帳號");

    private static string? RoleError(UserRole role) => Enum.IsDefined(role) ? null : "角色不正確";

    private static async Task<bool> IsLastAdminAsync(SimulatorDbContext db, UserEntity user) =>
        user is { Role: UserRole.Admin, IsEnabled: true }
        && !await db.Users.AnyAsync(u => u.Id != user.Id && u.Role == UserRole.Admin && u.IsEnabled);

    // ---------- 共用 ----------

    /// <param name="change">修改帳號，不允許時回傳錯誤訊息</param>
    private Task<UserResult> ChangeAsync(Guid id, Func<SimulatorDbContext, UserEntity, Task<string?>> change, string action) =>
        RunAsync(async db =>
        {
            if (await db.Users.FirstOrDefaultAsync(u => u.Id == id) is not { } user) return new UserResult(null, NotFound: true);
            if (await change(db, user) is { } error) return new(null, error);
            await SaveAsync(db);
            logger.LogInformation("[Auth] {Action}：{Username}", action, user.Username);
            return new(UserSnapshot.From(user));
        });

    private async Task<UserResult> RunAsync(Func<SimulatorDbContext, Task<UserResult>> action)
    {
        await _gate.WaitAsync();
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            return await action(db);
        }
        catch (Exception ex) when (IsDatabaseError(ex))
        {
            logger.LogError(ex, "[Auth] 無法存取資料庫");
            return new(null, "暫時無法連到資料庫，請稍後再試");
        }
        finally
        {
            _gate.Release();
        }
    }

    // EF Core 連線失敗時會包成 InvalidOperationException，所以要往內找
    private static bool IsDatabaseError(Exception? ex) => ex is not null && (ex is DbException || IsDatabaseError(ex.InnerException));

    private async Task SaveAsync(SimulatorDbContext db)
    {
        var changed = db.ChangeTracker.Entries<UserEntity>().Where(e => e.State is not EntityState.Unchanged)
            .Select(e => (e.Entity, Removed: e.State is EntityState.Deleted)).ToList();
        await db.SaveChangesAsync();

        var users = new Dictionary<Guid, UserSnapshot>(_users);
        foreach (var (user, removed) in changed)
            if (removed) users.Remove(user.Id);
            else users[user.Id] = UserSnapshot.From(user);
        _users = users;
    }
}
