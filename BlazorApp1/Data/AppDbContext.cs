using Microsoft.EntityFrameworkCore;

namespace BlazorApp1.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Beat> Beats => Set<Beat>();
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Beat>().HasIndex(x => x.Slug).IsUnique();
        b.Entity<Order>().HasIndex(x => x.PayPalOrderId).IsUnique();
        b.Entity<Order>().HasIndex(x => x.DownloadToken);

        // SQLite has no native decimal type; store money as TEXT to keep it exact.
        b.Entity<Beat>().Property(x => x.ExclusivePrice).HasConversion<string>();
        b.Entity<Beat>().Property(x => x.LeasePrice).HasConversion<string>();
        b.Entity<Order>().Property(x => x.Amount).HasConversion<string>();
        b.Entity<Order>().Property(x => x.Status).HasConversion<string>();
    }
}
