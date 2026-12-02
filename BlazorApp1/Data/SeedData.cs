using Microsoft.EntityFrameworkCore;

namespace BlazorApp1.Data;

public static class SeedData
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();

        // Additive upgrade for stores created before durable checkout claims.
        // Existing beats, orders and download links are left intact.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "CheckoutClaims" (
                "BeatId" INTEGER NOT NULL CONSTRAINT "PK_CheckoutClaims" PRIMARY KEY,
                "OrderId" INTEGER NOT NULL,
                "CreatedUtc" TEXT NOT NULL,
                "CaptureStartedUtc" TEXT NULL
            );
            """);
    }
}
