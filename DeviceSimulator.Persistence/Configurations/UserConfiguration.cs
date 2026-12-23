using DeviceSimulator.Persistence.Accounts;
using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeviceSimulator.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<UserEntity>
{
    public void Configure(EntityTypeBuilder<UserEntity> e)
    {
        e.ToTable("users", t => t.HasCheckConstraint("ck_users_role", "role IN ('Admin', 'Engineer')"));
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Username).HasMaxLength(AccountRules.MaxNameLength);
        e.HasIndex(x => x.Username).IsUnique();
        e.Property(x => x.DisplayName).HasMaxLength(AccountRules.MaxNameLength);
        e.Property(x => x.PasswordHash).HasMaxLength(200);
        e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
    }
}
