using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using GestionQ.Domain.Entities;

namespace GestionQ.Infrastructure.Data
{
    public class ApplicationDbContext : IdentityDbContext<IdentityUser>
{
    public bool IgnoreStockChangesForLogging { get; set; } = false;
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

        public DbSet<Customer> Customers { get; set; }
        public DbSet<Category> Categories { get; set; }
        public DbSet<SubCategory> SubCategories { get; set; }
        public DbSet<Product> Products { get; set; }
        public DbSet<ProductPresentation> ProductPresentations { get; set; }
        public DbSet<Sale> Sales { get; set; }
        public DbSet<SaleItem> SaleItems { get; set; }
        public DbSet<PaymentMethod> PaymentMethods { get; set; }
        public DbSet<SalePayment> SalePayments { get; set; }
        public DbSet<CashRegister> CashRegisters { get; set; }
        public DbSet<CashRegisterMovement> CashRegisterMovements { get; set; }
        public DbSet<Supplier> Suppliers { get; set; }
        public DbSet<SupplierPayment> SupplierPayments { get; set; }
        public DbSet<PaymentReceipt> PaymentReceipts { get; set; }
        public DbSet<PaymentReceiptAllocation> PaymentReceiptAllocations { get; set; }
        public DbSet<PaymentReceiptLine> PaymentReceiptLines { get; set; }
        public DbSet<SupplierAccountAdjustment> SupplierAccountAdjustments { get; set; }
        public DbSet<SupplierProductMapping> SupplierProductMappings { get; set; }
        public DbSet<CentralCashMovement> CentralCashMovements { get; set; }
        public DbSet<Purchase> Purchases { get; set; }
        public DbSet<PurchaseItem> PurchaseItems { get; set; }
        public DbSet<StockMovement> StockMovements { get; set; }
        public DbSet<TaxCondition> TaxConditions { get; set; }
        public DbSet<VatRate> VatRates { get; set; }
        public DbSet<ProductPrice> ProductPrices { get; set; }
        public DbSet<SystemSetting> SystemSettings { get; set; }
        public DbSet<PointOfSale> PointsOfSale { get; set; }
        public DbSet<ElectronicInvoice> ElectronicInvoices { get; set; }
        public DbSet<FiscalPrintJob> FiscalPrintJobs { get; set; }
        public DbSet<MercadoPagoConfig> MercadoPagoConfigs { get; set; }
        public DbSet<PromotionRule> PromotionRules { get; set; }
        public DbSet<PromotionRuleProduct> PromotionRuleProducts { get; set; }
        public DbSet<Department> Departments { get; set; }
        public DbSet<ProductChangeLog> ProductChangeLogs { get; set; }
        public DbSet<Branch> Branches { get; set; }
        public DbSet<BranchProduct> BranchProducts { get; set; }
        public DbSet<BranchPresentationPrice> BranchPresentationPrices { get; set; }
        public DbSet<StockTransfer> StockTransfers { get; set; }
        public DbSet<StockTransferItem> StockTransferItems { get; set; }
        public DbSet<UserBranch> UserBranches { get; set; }
        public DbSet<CustomerPaymentReceipt> CustomerPaymentReceipts { get; set; }
        public DbSet<CustomerPaymentAllocation> CustomerPaymentAllocations { get; set; }
        public DbSet<CustomerAccountAdjustment> CustomerAccountAdjustments { get; set; }
        public DbSet<PurchaseOrder> PurchaseOrders { get; set; }
        public DbSet<PurchaseOrderItem> PurchaseOrderItems { get; set; }
        public DbSet<Quote> Quotes { get; set; }
        public DbSet<QuoteItem> QuoteItems { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }
        public DbSet<MobileDevice> MobileDevices { get; set; }
        public DbSet<SupportIncident> SupportIncidents { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<ElectronicInvoice>()
                .HasOne(e => e.Sale)
                .WithOne(s => s.ElectronicInvoice)
                .HasForeignKey<ElectronicInvoice>(e => e.SaleId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<FiscalPrintJob>()
                .HasOne(f => f.Sale)
                .WithMany()
                .HasForeignKey(f => f.SaleId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PromotionRuleProduct>()
                .HasKey(pr => new { pr.PromotionRuleId, pr.ProductId });

            modelBuilder.Entity<Department>()
                .HasOne(d => d.VirtualProduct)
                .WithMany()
                .HasForeignKey(d => d.VirtualProductId)
                .OnDelete(DeleteBehavior.Restrict);

            // Multi-Branch configuration
            modelBuilder.Entity<Branch>()
                .HasIndex(b => b.Code)
                .IsUnique();

            modelBuilder.Entity<BranchProduct>()
                .HasIndex(bp => new { bp.BranchId, bp.ProductId })
                .IsUnique();

            modelBuilder.Entity<BranchProduct>()
                .HasOne(bp => bp.Branch)
                .WithMany(b => b.BranchProducts)
                .HasForeignKey(bp => bp.BranchId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<BranchProduct>()
                .HasOne(bp => bp.Product)
                .WithMany(p => p.BranchProducts)
                .HasForeignKey(bp => bp.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<BranchPresentationPrice>()
                .HasIndex(bpp => new { bpp.BranchId, bpp.ProductPresentationId })
                .IsUnique();

            modelBuilder.Entity<BranchPresentationPrice>()
                .HasOne(bpp => bpp.Branch)
                .WithMany(b => b.BranchPresentationPrices)
                .HasForeignKey(bpp => bpp.BranchId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<BranchPresentationPrice>()
                .HasOne(bpp => bpp.ProductPresentation)
                .WithMany()
                .HasForeignKey(bpp => bpp.ProductPresentationId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserBranch>()
                .HasIndex(ub => new { ub.UserId, ub.BranchId })
                .IsUnique();

            modelBuilder.Entity<UserBranch>()
                .HasOne(ub => ub.Branch)
                .WithMany(b => b.UserBranches)
                .HasForeignKey(ub => ub.BranchId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StockTransfer>()
                .HasOne(t => t.OriginBranch)
                .WithMany()
                .HasForeignKey(t => t.OriginBranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StockTransfer>()
                .HasOne(t => t.DestinationBranch)
                .WithMany()
                .HasForeignKey(t => t.DestinationBranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StockTransfer>()
                .HasOne(t => t.CreatedByUser)
                .WithMany()
                .HasForeignKey(t => t.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StockTransfer>()
                .HasOne(t => t.ReceivedByUser)
                .WithMany()
                .HasForeignKey(t => t.ReceivedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StockTransferItem>()
                .HasOne(i => i.StockTransfer)
                .WithMany(t => t.Items)
                .HasForeignKey(i => i.StockTransferId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StockTransferItem>()
                .HasOne(i => i.Product)
                .WithMany()
                .HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PointOfSale>()
                .HasOne(p => p.Branch)
                .WithMany(b => b.PointsOfSale)
                .HasForeignKey(p => p.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CashRegister>()
                .HasOne(c => c.Branch)
                .WithMany()
                .HasForeignKey(c => c.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Sale>()
                .HasOne(s => s.Branch)
                .WithMany()
                .HasForeignKey(s => s.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Purchase>()
                .HasOne(p => p.Branch)
                .WithMany()
                .HasForeignKey(p => p.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Purchase>()
                .HasOne(p => p.RelatedPurchase)
                .WithMany()
                .HasForeignKey(p => p.RelatedPurchaseId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<Purchase>()
                .HasOne(p => p.CreatedByUser)
                .WithMany()
                .HasForeignKey(p => p.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PaymentReceipt>()
                .HasOne(pr => pr.Supplier)
                .WithMany(s => s.PaymentReceipts)
                .HasForeignKey(pr => pr.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PaymentReceipt>()
                .HasOne(pr => pr.Purchase)
                .WithMany()
                .HasForeignKey(pr => pr.PurchaseId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<PaymentReceipt>()
                .HasOne(pr => pr.Branch)
                .WithMany()
                .HasForeignKey(pr => pr.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PaymentReceipt>()
                .HasOne(pr => pr.PaymentMethod)
                .WithMany()
                .HasForeignKey(pr => pr.PaymentMethodId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PaymentReceiptAllocation>()
                .HasOne(a => a.PaymentReceipt)
                .WithMany(pr => pr.Allocations)
                .HasForeignKey(a => a.PaymentReceiptId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PaymentReceiptAllocation>()
                .HasOne(a => a.Purchase)
                .WithMany(p => p.PaymentAllocations)
                .HasForeignKey(a => a.PurchaseId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PaymentReceiptLine>()
                .HasOne(l => l.PaymentReceipt)
                .WithMany(pr => pr.Lines)
                .HasForeignKey(l => l.PaymentReceiptId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PaymentReceiptLine>()
                .HasOne(l => l.PaymentMethod)
                .WithMany()
                .HasForeignKey(l => l.PaymentMethodId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SupplierAccountAdjustment>()
                .HasOne(a => a.Supplier)
                .WithMany(s => s.Adjustments)
                .HasForeignKey(a => a.SupplierId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SupplierAccountAdjustment>()
                .HasOne(a => a.Branch)
                .WithMany()
                .HasForeignKey(a => a.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SupplierAccountAdjustment>()
                .HasOne(a => a.User)
                .WithMany()
                .HasForeignKey(a => a.UserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<SupplierProductMapping>()
                .HasOne(m => m.Supplier)
                .WithMany()
                .HasForeignKey(m => m.SupplierId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SupplierProductMapping>()
                .HasOne(m => m.Product)
                .WithMany()
                .HasForeignKey(m => m.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SupplierProductMapping>()
                .HasIndex(m => new { m.SupplierId, m.SupplierSku });

            // Vínculo 1:1 opcional Cliente <-> Proveedor (doble rol sin duplicar datos)
            modelBuilder.Entity<Supplier>()
                .HasOne(s => s.LinkedCustomer)
                .WithOne(c => c.LinkedSupplier)
                .HasForeignKey<Supplier>(s => s.LinkedCustomerId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Supplier>()
                .HasIndex(s => s.LinkedCustomerId)
                .IsUnique()
                .HasFilter("[LinkedCustomerId] IS NOT NULL");

            modelBuilder.Entity<StockMovement>()
                .HasOne(sm => sm.Branch)
                .WithMany()
                .HasForeignKey(sm => sm.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StockMovement>()
                .HasOne(sm => sm.StockTransfer)
                .WithMany()
                .HasForeignKey(sm => sm.StockTransferId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<CentralCashMovement>()
                .HasOne(m => m.Branch)
                .WithMany()
                .HasForeignKey(m => m.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ProductPrice>()
                .HasOne(pp => pp.Branch)
                .WithMany()
                .HasForeignKey(pp => pp.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ProductChangeLog>()
                .HasOne(pcl => pcl.Branch)
                .WithMany()
                .HasForeignKey(pcl => pcl.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            // Cuentas Corrientes de Clientes y Cobranzas
            modelBuilder.Entity<CustomerPaymentReceipt>()
                .HasOne(r => r.Customer)
                .WithMany(c => c.PaymentReceipts)
                .HasForeignKey(r => r.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CustomerPaymentReceipt>()
                .HasOne(r => r.Branch)
                .WithMany()
                .HasForeignKey(r => r.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CustomerPaymentReceipt>()
                .HasOne(r => r.PaymentMethod)
                .WithMany()
                .HasForeignKey(r => r.PaymentMethodId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CustomerPaymentReceipt>()
                .HasOne(r => r.User)
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<CustomerPaymentAllocation>()
                .HasOne(a => a.CustomerPaymentReceipt)
                .WithMany(r => r.Allocations)
                .HasForeignKey(a => a.CustomerPaymentReceiptId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CustomerPaymentAllocation>()
                .HasOne(a => a.Sale)
                .WithMany()
                .HasForeignKey(a => a.SaleId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CustomerAccountAdjustment>()
                .HasOne(a => a.Customer)
                .WithMany(c => c.Adjustments)
                .HasForeignKey(a => a.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CustomerAccountAdjustment>()
                .HasOne(a => a.Branch)
                .WithMany()
                .HasForeignKey(a => a.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CustomerAccountAdjustment>()
                .HasOne(a => a.User)
                .WithMany()
                .HasForeignKey(a => a.UserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<CentralCashMovement>()
                .HasOne(m => m.CustomerPaymentReceipt)
                .WithMany()
                .HasForeignKey(m => m.CustomerPaymentReceiptId)
                .OnDelete(DeleteBehavior.SetNull);

            // Órdenes de Compra
            modelBuilder.Entity<PurchaseOrder>()
                .HasOne(po => po.Supplier)
                .WithMany()
                .HasForeignKey(po => po.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PurchaseOrder>()
                .HasOne(po => po.Branch)
                .WithMany()
                .HasForeignKey(po => po.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PurchaseOrder>()
                .HasOne(po => po.ConvertedPurchase)
                .WithMany()
                .HasForeignKey(po => po.ConvertedPurchaseId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PurchaseOrder>()
                .HasOne(po => po.CreatedByUser)
                .WithMany()
                .HasForeignKey(po => po.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PurchaseOrderItem>()
                .HasOne(i => i.PurchaseOrder)
                .WithMany(po => po.Items)
                .HasForeignKey(i => i.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PurchaseOrderItem>()
                .HasOne(i => i.Product)
                .WithMany()
                .HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.Restrict);

            // Presupuestos / Cotizaciones
            modelBuilder.Entity<Quote>()
                .HasOne(q => q.Customer)
                .WithMany()
                .HasForeignKey(q => q.CustomerId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Quote>()
                .HasOne(q => q.Branch)
                .WithMany()
                .HasForeignKey(q => q.BranchId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Quote>()
                .HasOne(q => q.ConvertedSale)
                .WithMany()
                .HasForeignKey(q => q.ConvertedSaleId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Quote>()
                .HasOne(q => q.CreatedByUser)
                .WithMany()
                .HasForeignKey(q => q.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<QuoteItem>()
                .HasOne(i => i.Quote)
                .WithMany(q => q.Items)
                .HasForeignKey(i => i.QuoteId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<QuoteItem>()
                .HasOne(i => i.Product)
                .WithMany()
                .HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.SetNull);

            // Auditoría Operativa
            modelBuilder.Entity<AuditLog>()
                .HasIndex(a => a.Timestamp);

            modelBuilder.Entity<AuditLog>()
                .HasIndex(a => a.Module);

            // Unicidad estricta de códigos de barras (permite NULL o vacío, bloquea duplicados reales)
            modelBuilder.Entity<Product>()
                .HasIndex(p => p.Barcode)
                .IsUnique()
                .HasFilter("[Barcode] IS NOT NULL AND [Barcode] <> ''");

            modelBuilder.Entity<ProductPresentation>()
                .HasIndex(pr => pr.Barcode)
                .IsUnique()
                .HasFilter("[Barcode] IS NOT NULL AND [Barcode] <> ''");

            // Dispositivos Móviles (Escáner PDA)
            modelBuilder.Entity<MobileDevice>()
                .HasIndex(d => d.DeviceToken)
                .IsUnique();

            modelBuilder.Entity<MobileDevice>()
                .HasOne(d => d.Branch)
                .WithMany()
                .HasForeignKey(d => d.BranchId)
                .OnDelete(DeleteBehavior.SetNull);

            // Agente IA de Soporte Técnico
            modelBuilder.Entity<SupportIncident>()
                .HasIndex(s => s.FingerprintHash);

            modelBuilder.Entity<SupportIncident>()
                .HasIndex(s => s.Status);

            modelBuilder.Entity<SupportIncident>()
                .HasIndex(s => s.CreatedAt);
        }

        public override int SaveChanges()
        {
            ProcessProductChanges();
            return base.SaveChanges();
        }

        public override System.Threading.Tasks.Task<int> SaveChangesAsync(System.Threading.CancellationToken cancellationToken = default)
        {
            ProcessProductChanges();
            return base.SaveChangesAsync(cancellationToken);
        }



        private void ProcessProductChanges()
        {
            // Normalizar códigos de barras en presentaciones para evitar duplicados por espacios
            foreach (var presEntry in ChangeTracker.Entries<ProductPresentation>()
                .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified))
            {
                presEntry.Entity.Barcode = (presEntry.Entity.Barcode ?? string.Empty).Trim();
            }

            var entries = ChangeTracker.Entries<Product>()
                .Where(e => e.State == EntityState.Modified || e.State == EntityState.Added)
                .ToList(); // Evaluamos antes de agregar nuevos registros

            foreach (var entry in entries)
            {
                // Normalizar Barcode: trim y vacío -> null para mantener unicidad limpia
                entry.Entity.Barcode = string.IsNullOrWhiteSpace(entry.Entity.Barcode)
                    ? null
                    : entry.Entity.Barcode.Trim();

                if (entry.State == EntityState.Modified)
                {
                    var hasRelevantChanges = entry.Properties.Any(p => p.IsModified && 
                        p.Metadata.Name != "LastModified" && 
                        p.Metadata.Name != "CreationDate" && 
                        p.Metadata.Name != "NeedsLabelPrint");

                    if (hasRelevantChanges)
                    {
                        entry.Entity.LastModified = System.DateTime.Now;
                    }
                }

                string changes = "";
                if (entry.State == EntityState.Added)
                {
                    changes = "Creación de artículo";
                }
                else
                {
                    var changeParts = new System.Collections.Generic.List<string>();
                    foreach(var prop in entry.Properties.Where(p => p.IsModified))
                    {
                        var propName = prop.Metadata.Name;
                        if (propName == "LastModified" || propName == "CreationDate" || propName == "NeedsLabelPrint") continue;
                        
                        string original = prop.OriginalValue?.ToString() ?? "N/A";
                        string current = prop.CurrentValue?.ToString() ?? "N/A";
                        
                                                if (original != current)
                        {
                            if (propName == "Stock" && IgnoreStockChangesForLogging) continue;

                            string nombreES = propName switch {
                                "Price" => "Precio",
                                "Stock" => "Stock",
                                "Name" => "Nombre",
                                "InternalCode" => "Código Int.",
                                "Barcode" => "Cód. Barras",
                                "IsActive" => "Estado",
                                "Cost" => "Costo",
                                "IsPesable" => "Pesable",
                                "IsFractionable" => "Fraccionable",
                                "SendToScale" => "Enviar a Balanza",
                                "IsScaleNovelty" => "Novedad Balanza",
                                "MinimumStock" => "Stock Mínimo",
                                "ExpirationDays" => "Días Venc.",
                                "VatRateId" => "Tasa IVA",
                                "SubCategoryId" => "Subcategoría",
                                "ShortDescriptionScale" => "Desc. Balanza",
                                _ => propName
                            };

                            if (original == "True") original = "Sí";
                            if (original == "False") original = "No";
                            if (current == "True") current = "Sí";
                            if (current == "False") current = "No";

                            if (propName == "Price" || propName == "Cost") {
                                decimal.TryParse(original, out decimal oPrice);
                                decimal.TryParse(current, out decimal cPrice);
                                original = oPrice.ToString("C2");
                                current = cPrice.ToString("C2");
                            }

                            changeParts.Add($"{nombreES} ({original} -> {current})");
                        }
                    }
                    if (changeParts.Count == 0) continue; 
                    changes = string.Join(", ", changeParts);
                }

                this.Set<ProductChangeLog>().Add(new ProductChangeLog
                {
                    Product = entry.Entity,
                    ProductName = entry.Entity.Name,
                    ChangeDescription = changes,
                    DateChanged = System.DateTime.Now,
                    DateSentToPos = null // Pendiente
                });
            }
        }
    }
}


