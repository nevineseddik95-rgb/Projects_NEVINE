using System;
using Microsoft.EntityFrameworkCore;
using ProductStore.Api.Models;
using ProductStore.Api.Endpoints;
using productStore.Api.Models;

namespace productStore.Api.Data;

public class ProductStoreContext(DbContextOptions<ProductStoreContext> options)
: DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductGroup> ProductGroups => Set<ProductGroup>();
    public DbSet<Genre> Genres => Set<Genre>();
    public DbSet<Material> Materials => Set<Material>();
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();

    public DbSet<Color> Colors => Set<Color>();
    public DbSet<Size> Sizes => Set<Size>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Command> Commands => Set<Command>();
    public DbSet<CommandItem> CommandItems => Set<CommandItem>();
    public DbSet<StoredImage> StoredImages => Set<StoredImage>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<PaymentSetting> PaymentSettings => Set<PaymentSetting>();
    public DbSet<BackupReport> BackupReports => Set<BackupReport>();

protected override void OnModelCreating(ModelBuilder b)
{
    base.OnModelCreating(b);
    b.Entity<BackupReport>(e =>
    {
        e.Property(r => r.Status).HasMaxLength(20);
        e.Property(r => r.Recipient).HasMaxLength(320);
        e.Property(r => r.FileName).HasMaxLength(260);
        e.Property(r => r.LastError).HasMaxLength(1500);
        e.HasIndex(r => r.OnDate).IsUnique();
    });
    b.Entity<PaymentSetting>(e =>
    {
        e.HasKey(s => s.Id);
        e.Property(s => s.MVolaNumber).HasMaxLength(32);
        e.Property(s => s.Instructions).HasMaxLength(600);
    });
    b.Entity<AdminUser>(e =>
    {
        e.Property(u => u.Username).HasMaxLength(100);
        e.Property(u => u.Phone).HasMaxLength(20);
        e.HasIndex(u => u.Username).IsUnique();
    });
    b.Entity<Command>(e =>
    {
        e.HasIndex(c => c.ReferenceNumber).IsUnique();
        e.HasIndex(c => c.CreatedAt);
        e.HasIndex(c => c.CreatedByAdminId);
        e.Property(c => c.CommissionAmount).HasPrecision(18, 2);
        e.Property(c => c.CommissionPaidAmount).HasPrecision(18, 2);
        e.Property(c => c.CommissionPaymentNote).HasMaxLength(1000);
        e.Property(c => c.CustomizeName).HasMaxLength(200);
        e.Property(c => c.CreatedByAdminName).HasMaxLength(100);
        e.Property(c => c.CreatedByAdminRole).HasMaxLength(20);
        e.Property(c => c.CreatedByAdminPhone).HasMaxLength(20);
        e.Property(c => c.CountryName).HasMaxLength(60);
        e.Property(c => c.Currency).HasMaxLength(5);
        e.Property(c => c.TotalInCurrency).HasPrecision(18, 2);
        // An order keeps the country name it was placed with even after the owner retires the country.
        e.HasOne<Country>()
            .WithMany()
            .HasForeignKey(c => c.CountryId)
            .OnDelete(DeleteBehavior.SetNull);
        e.HasOne<ProductStore.Api.Models.AdminUser>()
            .WithMany()
            .HasForeignKey(c => c.CreatedByAdminId)
            .OnDelete(DeleteBehavior.SetNull);
        e.HasIndex(c => c.PaymentReference)
            .IsUnique()
            .HasFilter("\"PaymentReference\" IS NOT NULL AND \"PaymentReference\" <> ''");
        e.HasIndex(c => c.TrackingNumber)
            .IsUnique()
            .HasFilter("\"TrackingNumber\" IS NOT NULL AND \"TrackingNumber\" <> ''");
    });
    b.Entity<StoredImage>(e =>
    {
        e.Property(i => i.FileName).HasMaxLength(128);
        e.Property(i => i.ContentType).HasMaxLength(50);
        e.HasKey(i => i.FileName);
    });
    b.Entity<Material>(e => e.Property(m => m.Name).HasMaxLength(60));
    b.Entity<Country>(e =>
    {
        e.Property(c => c.Name).HasMaxLength(60);
        e.Property(c => c.Currency).HasMaxLength(5);
        e.Property(c => c.Symbol).HasMaxLength(6);
        e.Property(c => c.DialCode).HasMaxLength(8);
        e.Property(c => c.KmfPerUnit).HasPrecision(18, 4);
        e.HasIndex(c => c.Name).IsUnique();
    });
    b.Entity<PaymentMethod>(e =>
    {
        e.Property(m => m.Name).HasMaxLength(60);
        e.Property(m => m.Number).HasMaxLength(32);
        e.Property(m => m.Instructions).HasMaxLength(600);
        e.HasOne(m => m.Country)
            .WithMany()
            .HasForeignKey(m => m.CountryId)
            .OnDelete(DeleteBehavior.Cascade);
    });
    b.Entity<Product>(e =>
    {
        e.Property(p => p.Description).HasMaxLength(2000);
        // A material is a label the owner can retire; the models that carry it stay in the catalogue.
        e.HasOne(p => p.Material)
            .WithMany()
            .HasForeignKey(p => p.MaterialId)
            .OnDelete(DeleteBehavior.SetNull);
        e.HasOne(p => p.ProductGroup)
            .WithMany()
            .HasForeignKey(p => p.ProductGroupId)
            .OnDelete(DeleteBehavior.SetNull);
    });
    b.Entity<ProductGroup>(e =>
    {
        e.Property(g => g.Name).HasMaxLength(80);
        e.Property(g => g.Description).HasMaxLength(2000);
        e.HasIndex(g => new { g.GenreId, g.Name }).IsUnique();
        // A product stays in its category until the owner moves it, so the category cannot vanish under it.
        e.HasOne(g => g.Genre)
            .WithMany()
            .HasForeignKey(g => g.GenreId)
            .OnDelete(DeleteBehavior.Restrict);
    });
}
}
