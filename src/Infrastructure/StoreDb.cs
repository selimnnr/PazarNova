using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PazarNova.Domain;

namespace PazarNova.Infrastructure;

public sealed class StoreDb(DbContextOptions<StoreDb> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Purchase> Orders => Set<Purchase>();
    public DbSet<OutboxEvent> Outbox => Set<OutboxEvent>();
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<Purchase>().HasIndex(x => new { x.Owner, x.Created });
        builder.Entity<OutboxEvent>().HasIndex(x => new { x.Sent, x.Created });
    }
}
