using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Kutuva.Domain;

namespace Kutuva.Infrastructure;

public sealed class StoreDb(DbContextOptions<StoreDb> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<ShopProfile> Profiles => Set<ShopProfile>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Address> Addresses => Set<Address>();
    public DbSet<Purchase> Orders => Set<Purchase>();
    public DbSet<OrderNote> OrderNotes => Set<OrderNote>();
    public DbSet<RoleHistory> RoleHistory => Set<RoleHistory>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<Product>().Property(p => p.Stock).IsConcurrencyToken();
        builder.Entity<ShopProfile>().Property(p => p.Role).IsConcurrencyToken();
        builder.Entity<ShopProfile>().Property(p => p.Suspended).IsConcurrencyToken();
        builder.Entity<ShopProfile>()
            .HasIndex(p => p.Role)
            .IsUnique()
            .HasFilter("\"Role\" = 'super_admin'");
        builder.Entity<Address>().HasIndex(x => new { x.Owner, x.IsDefault });
        builder.Entity<Purchase>().HasIndex(x => new { x.Owner, x.Created });
        builder.Entity<OrderNote>().HasKey(x => x.OrderId);
        builder.Entity<OrderNote>()
            .HasOne<Purchase>()
            .WithOne()
            .HasForeignKey<OrderNote>(x => x.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<RoleHistory>().HasIndex(x => new { x.AccountId, x.Changed });
    }
}
