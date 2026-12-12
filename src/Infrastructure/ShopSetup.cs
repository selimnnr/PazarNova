using Microsoft.EntityFrameworkCore;
using PazarNova.Domain;
namespace PazarNova.Infrastructure;

public static class ShopSetup
{
    // Additive upgrade for stores created before profiles were introduced.
    public static async Task UpgradeAsync(StoreDb db)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Profiles" (
                "Id" text PRIMARY KEY, "Name" text NOT NULL, "Shop" text NOT NULL, "Role" text NOT NULL
            )
            """);
        bool old;
        await using (var cmd = db.Database.GetDbConnection().CreateCommand())
        {
            cmd.Transaction = Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(tx);
            cmd.CommandText = "SELECT * FROM \"Products\" WHERE 1=0";
            await using var reader = await cmd.ExecuteReaderAsync();
            old = !Enumerable.Range(0,reader.FieldCount).Any(i => reader.GetName(i) == "SellerId");
        }
        if (old)
        {
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN "SellerId" text NOT NULL DEFAULT ''""");
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN "Active" boolean NOT NULL DEFAULT TRUE""");
            if (db.Database.IsNpgsql()) await AdvanceSequence(db);
        }
        await tx.CommitAsync();
    }

    public static Task AdvanceSequence(StoreDb db) => db.Database.ExecuteSqlRawAsync("""
        SELECT setval(pg_get_serial_sequence('"Products"', 'Id'), (SELECT MAX("Id") FROM "Products"))
        """);

    public static async Task GrantAdminAsync(StoreDb db, string userId)
    {
        if (!await db.Users.AnyAsync(x => x.Id == userId)) throw new ArgumentException("Kullanıcı bulunamadı.");
        var profile = await db.Profiles.FindAsync(userId);
        if (profile == null) db.Profiles.Add(profile = new ShopProfile { Id = userId });
        profile.Role = "admin";
        await db.SaveChangesAsync();
        Console.WriteLine("Yönetici yetkisi tanımlandı.");
    }
}
