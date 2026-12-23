using DeviceSimulator.Persistence.Accounts;
using DeviceSimulator.Persistence.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DeviceSimulator.Persistence.Seeding;

/// <summary>
/// 建立預設帳號。和範例設備分開記錄：已經在使用的資料庫更新後也要建立，否則沒有人能登入；
/// 也不受 SeedDemoData 影響。
/// </summary>
internal sealed class AccountSeeder(
    IPasswordHasher<UserEntity> hasher, IOptions<AccountOptions> options, TimeProvider time, ILogger<AccountSeeder> logger)
{
    private const string Admin = "admin";
    private const string Engineer = "engineer";

    public async Task SeedAsync(SimulatorDbContext db, CancellationToken ct)
    {
        var seed = options.Value.Seed;
        if (!await db.SeedHistories.AnyAsync(h => h.Key == SeedHistoryEntity.Accounts, ct))
        {
            var now = time.GetUtcNow();
            db.Users.Add(Create(Admin, "系統管理員", UserRole.Admin, seed.AdminPassword, now));
            db.Users.Add(Create(Engineer, "設備工程師", UserRole.Engineer, seed.EngineerPassword, now));
            db.SeedHistories.Add(new SeedHistoryEntity(SeedHistoryEntity.Accounts, now));
            await db.SaveChangesAsync(ct);
            logger.LogInformation("[Auth] 已建立預設帳號：{Admin}、{Engineer}", Admin, Engineer);
        }

        await ResetAdminAsync(db, ct);
        await WarnInitialPasswordsAsync(db, seed, ct);
    }

    private UserEntity Create(string username, string displayName, UserRole role, string password, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(password)) throw new InvalidOperationException($"{username} 的初始密碼不能是空的，請檢查 AUTH__SEED__* 設定");
        var user = UserEntity.Create(username, displayName, role, now);
        user.SetPassword(hasher.HashPassword(user, password), mustChange: true);
        return user;
    }

    private async Task ResetAdminAsync(SimulatorDbContext db, CancellationToken ct)
    {
        if (options.Value.ResetAdminPassword is not { Length: > 0 } password) return;

        var admin = await db.Users.FirstOrDefaultAsync(u => u.Username == Admin, ct);
        if (admin is null) db.Users.Add(Create(Admin, "系統管理員", UserRole.Admin, password, time.GetUtcNow()));
        else
        {
            admin.ChangeRole(UserRole.Admin);
            admin.Enable();
            admin.SetPassword(hasher.HashPassword(admin, password), mustChange: true);
        }
        await db.SaveChangesAsync(ct);
        logger.LogWarning("[Auth] 已重設 {Username} 的密碼。請移除 AUTH__RESETADMINPASSWORD，否則每次啟動都會重設", Admin);
    }

    private async Task WarnInitialPasswordsAsync(SimulatorDbContext db, AccountOptions.SeedOptions seed, CancellationToken ct)
    {
        var pending = await db.Users.AsNoTracking()
            .Where(u => u.MustChangePassword && (u.Username == Admin || u.Username == Engineer)).ToListAsync(ct);
        var names = pending.Where(u => hasher.VerifyHashedPassword(u, u.PasswordHash,
                u.Username == Admin ? seed.AdminPassword : seed.EngineerPassword) is not PasswordVerificationResult.Failed)
            .Select(u => u.Username).ToList();
        if (names.Count > 0) logger.LogWarning("[Auth] 仍在使用初始密碼，請盡快登入修改：{Usernames}", string.Join("、", names));
    }
}
