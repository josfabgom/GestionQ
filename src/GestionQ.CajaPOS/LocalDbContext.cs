using Microsoft.EntityFrameworkCore;
using GestionQ.Domain.Entities;
using System.IO;
using System;

namespace GestionQ.CajaPOS
{
    public class LocalDbContext : DbContext
    {
        public DbSet<Product> Products { get; set; }
        public DbSet<Customer> Customers { get; set; }
        public DbSet<Department> Departments { get; set; }
        public DbSet<Sale> Sales { get; set; }
        public DbSet<SaleItem> SaleItems { get; set; }
        public DbSet<CashRegisterMovement> Movements { get; set; }
        public DbSet<PaymentMethod> PaymentMethods { get; set; }
        public DbSet<SalePayment> SalePayments { get; set; }
        public DbSet<SystemSetting> SystemSettings { get; set; }
        public DbSet<OfflineCashRegister> OfflineCashRegisters { get; set; }
        public DbSet<ProductPresentation> ProductPresentations { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            string dbPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "caja_local.db");
            optionsBuilder.UseSqlite($"Data Source={dbPath}");
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            
            // Add a shadow property for local syncing of customers
            modelBuilder.Entity<Customer>().Property<bool>("IsSynced").HasDefaultValue(true);

            // Evitar que EF intente crear tablas para dependencias que no usamos localmente
            modelBuilder.Ignore<Microsoft.AspNetCore.Identity.IdentityUser>();
            modelBuilder.Ignore<VatRate>();
            modelBuilder.Ignore<TaxCondition>();
            modelBuilder.Ignore<SubCategory>();
            modelBuilder.Ignore<ProductPrice>();
            modelBuilder.Ignore<CashRegister>();
            modelBuilder.Ignore<PointOfSale>();
            modelBuilder.Ignore<ElectronicInvoice>();
            modelBuilder.Ignore<Branch>();
            modelBuilder.Ignore<BranchProduct>();
            modelBuilder.Ignore<BranchPresentationPrice>();
            modelBuilder.Ignore<StockTransfer>();
            modelBuilder.Ignore<StockTransferItem>();
            modelBuilder.Ignore<UserBranch>();
            
            // Ignore navigation properties to avoid Foreign Key constraints
            // which prevent us from easily truncating tables during sync
            modelBuilder.Entity<Sale>().Ignore(s => s.Customer);
            modelBuilder.Entity<Sale>().Ignore(s => s.PosTicketNumber);
            modelBuilder.Entity<Sale>().Ignore(s => s.BranchId);
            modelBuilder.Entity<Sale>().Ignore(s => s.Branch);
            modelBuilder.Entity<Product>().Ignore(p => p.BranchProducts);
            modelBuilder.Entity<SaleItem>().Ignore(si => si.Product);
            modelBuilder.Entity<SalePayment>().Ignore(sp => sp.PaymentMethod);
            modelBuilder.Entity<Department>().Ignore(d => d.VirtualProduct);
            modelBuilder.Entity<ProductPresentation>().Ignore(p => p.Product);
        }
    }
}

