using System.Security.Claims;
using GestionQ.Domain.Constants;
using GestionQ.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Services
{
    /// <summary>
    /// Ejecuta migraciones, seeding y correcciones históricas en segundo plano
    /// para no bloquear el arranque del Servicio de Windows (evita Error 1053 / timeout de 30s)
    /// y reintenta automáticamente si SQL Server aún está iniciando tras prender la PC.
    /// </summary>
    public class DatabaseInitializationService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<DatabaseInitializationService> _logger;

        public DatabaseInitializationService(
            IServiceProvider serviceProvider,
            ILogger<DatabaseInitializationService> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            const int maxAttempts = 20;

            for (int attempt = 1; attempt <= maxAttempts && !stoppingToken.IsCancellationRequested; attempt++)
            {
                try
                {
                    await InitializeDatabaseAsync(stoppingToken);
                    _logger.LogInformation("Inicialización de base de datos completada en intento {Attempt}.", attempt);
                    return;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    var delaySeconds = Math.Min(5 * attempt, 30);
                    _logger.LogWarning(ex,
                        "Intento {Attempt}/{MaxAttempts} de inicialización de BD falló. Reintentando en {Delay}s...",
                        attempt, maxAttempts, delaySeconds);

                    LogStartupIssue($"Intento {attempt}/{maxAttempts} falló: {ex.Message}");

                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }

        private async Task InitializeDatabaseAsync(CancellationToken stoppingToken)
        {
            using var scope = _serviceProvider.CreateScope();
            var services = scope.ServiceProvider;

            var dbContext = services.GetRequiredService<ApplicationDbContext>();
            await dbContext.Database.MigrateAsync(stoppingToken);

            try
            {
                await dbContext.Database.ExecuteSqlRawAsync(
                    "IF SUSER_ID('NT AUTHORITY\\SYSTEM') IS NOT NULL ALTER SERVER ROLE sysadmin ADD MEMBER [NT AUTHORITY\\SYSTEM];",
                    stoppingToken);
            }
            catch
            {
                // Ignorar si no tiene permisos para modificar roles de servidor
            }

            var userManager = services.GetRequiredService<UserManager<IdentityUser>>();
            var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

            var roles = new[] { "Admin", "Vendedor", "Cajero" };
            foreach (var role in roles)
            {
                if (!await roleManager.RoleExistsAsync(role))
                {
                    await roleManager.CreateAsync(new IdentityRole(role));
                }

                if (role == "Admin")
                {
                    var adminRole = await roleManager.FindByNameAsync("Admin");
                    if (adminRole != null)
                    {
                        var existingClaims = await roleManager.GetClaimsAsync(adminRole);
                        var allPermissions = Permissions.GenerateAllPermissions();
                        foreach (var permission in allPermissions)
                        {
                            if (!existingClaims.Any(c => c.Type == "Permission" && c.Value == permission))
                            {
                                await roleManager.AddClaimAsync(adminRole, new Claim("Permission", permission));
                            }
                        }
                    }
                }
            }

            var adminEmail = "admin@gestionq.com";
            var adminUser = await userManager.FindByEmailAsync(adminEmail);
            if (adminUser == null)
            {
                var user = new IdentityUser { UserName = adminEmail, Email = adminEmail, EmailConfirmed = true };
                var result = await userManager.CreateAsync(user, "Admin123");
                if (result.Succeeded)
                {
                    await userManager.AddToRoleAsync(user, "Admin");
                }
            }
            else
            {
                var token = await userManager.GeneratePasswordResetTokenAsync(adminUser);
                await userManager.ResetPasswordAsync(adminUser, token, "Admin123");

                if (!await userManager.IsInRoleAsync(adminUser, "Admin"))
                {
                    await userManager.AddToRoleAsync(adminUser, "Admin");
                }
            }

            await DbSeeder.InitializeAsync(dbContext);

            try
            {
                await EnsureMultiBranchDataAsync(dbContext, services.GetRequiredService<IConfiguration>(), stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error inicializando datos multi-sucursal.");
            }

            try
            {
                await HistoricCentralCashFix.Run(_serviceProvider);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error corriendo corrección histórica de Caja Central.");
            }

            try
            {
                await EnsurePurchasesAndSupplierPaymentsDataAsync(dbContext, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error normalizando datos históricos de Compras y Pagos a Proveedores.");
            }

            try
            {
                await EnsureDualRoleLinksByCuitAsync(dbContext, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error auto-vinculando clientes y proveedores por CUIT.");
            }
        }

        private static async Task EnsureDualRoleLinksByCuitAsync(
            ApplicationDbContext dbContext,
            CancellationToken stoppingToken)
        {
            var unlinkedSuppliers = await dbContext.Suppliers
                .Where(s => s.LinkedCustomerId == null && s.TaxId != null && s.TaxId != "")
                .ToListAsync(stoppingToken);

            if (!unlinkedSuppliers.Any()) return;

            var linkedCustomerIds = new HashSet<int>(
                await dbContext.Suppliers
                    .Where(s => s.LinkedCustomerId != null)
                    .Select(s => s.LinkedCustomerId!.Value)
                    .ToListAsync(stoppingToken));

            var customersWithCuit = await dbContext.Customers
                .AsNoTracking()
                .Where(c => c.Cuit != null && c.Cuit != "")
                .Select(c => new { c.Id, c.Cuit })
                .ToListAsync(stoppingToken);

            var customerByCuit = new Dictionary<string, int>();
            foreach (var c in customersWithCuit)
            {
                if (linkedCustomerIds.Contains(c.Id)) continue;
                var digits = new string(c.Cuit!.Where(char.IsDigit).ToArray());
                if (digits.Length == 11 && !customerByCuit.ContainsKey(digits))
                {
                    customerByCuit[digits] = c.Id;
                }
            }

            bool changed = false;
            foreach (var sup in unlinkedSuppliers)
            {
                var digits = new string(sup.TaxId!.Where(char.IsDigit).ToArray());
                if (digits.Length == 11 && customerByCuit.TryGetValue(digits, out int custId))
                {
                    sup.LinkedCustomerId = custId;
                    customerByCuit.Remove(digits);
                    changed = true;
                }
            }

            if (changed)
            {
                await dbContext.SaveChangesAsync(stoppingToken);
            }
        }

        private static async Task EnsurePurchasesAndSupplierPaymentsDataAsync(
            ApplicationDbContext dbContext,
            CancellationToken stoppingToken)
        {
            var marker = await dbContext.SystemSettings
                .FirstOrDefaultAsync(s => s.Key == "PurchasesV2BackfillDone", stoppingToken);
            if (marker != null && marker.Value == "true") return;

            var mainBranchId = await dbContext.Branches
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Id)
                .Select(b => (int?)b.Id)
                .FirstOrDefaultAsync(stoppingToken);

            // 1. Backfill de campos nuevos en Purchases históricos
            var legacyPurchases = await dbContext.Purchases
                .Where(p => p.InvoiceDate.Year < 2000 || (p.NetAmount == 0 && p.TotalAmount > 0 && p.ExemptAmount == 0))
                .ToListAsync(stoppingToken);

            foreach (var p in legacyPurchases)
            {
                if (p.InvoiceDate.Year < 2000) p.InvoiceDate = p.Date.Date;
                if (p.NetAmount == 0 && p.TotalAmount > 0 && p.ExemptAmount == 0)
                {
                    p.NetAmount = p.TotalAmount;
                }
            }

            // 2. Backfill de PaymentReceipts históricos (crear Lines y Allocations faltantes)
            var legacyReceipts = await dbContext.PaymentReceipts
                .Include(r => r.Lines)
                .Include(r => r.Allocations)
                .ToListAsync(stoppingToken);

            foreach (var r in legacyReceipts)
            {
                if (r.PaymentDate.Year < 2000) r.PaymentDate = r.Date.Date;
                if (r.BranchId == null && mainBranchId.HasValue) r.BranchId = mainBranchId;

                if (!r.Lines.Any() && r.PaymentMethodId.HasValue)
                {
                    r.Lines.Add(new GestionQ.Domain.Entities.PaymentReceiptLine
                    {
                        PaymentMethodId = r.PaymentMethodId.Value,
                        Amount = r.Amount,
                        ReferenceNumber = r.ReferenceNumber,
                        CheckNumber = r.CheckNumber,
                        CheckBank = r.CheckBank,
                        CheckDueDate = r.CheckDueDate,
                        CheckStatus = string.IsNullOrWhiteSpace(r.CheckNumber)
                            ? GestionQ.Domain.Entities.CheckClearingStatus.None
                            : GestionQ.Domain.Entities.CheckClearingStatus.Pending,
                        AffectsCentralCash = true
                    });
                }

                if (!r.Allocations.Any() && r.PurchaseId.HasValue)
                {
                    r.Allocations.Add(new GestionQ.Domain.Entities.PaymentReceiptAllocation
                    {
                        PurchaseId = r.PurchaseId.Value,
                        AmountApplied = r.Amount
                    });
                }
                else if (!r.Allocations.Any() && r.SupplierId.HasValue)
                {
                    r.UnallocatedAmount = r.Amount;
                }
            }

            // 3. Migrar registros legacy de SupplierPayments hacia PaymentReceipts
            var legacySupplierPayments = await dbContext.SupplierPayments
                .AsNoTracking()
                .OrderBy(sp => sp.Id)
                .ToListAsync(stoppingToken);

            if (legacySupplierPayments.Any())
            {
                int nextOpId = (await dbContext.PaymentReceipts.MaxAsync(r => (int?)r.Id, stoppingToken) ?? 0) + 1;
                foreach (var sp in legacySupplierPayments)
                {
                    string markerNote = $"[Migrado SupplierPayment #{sp.Id}]";
                    bool alreadyMigrated = await dbContext.PaymentReceipts
                        .AnyAsync(r => r.Notes != null && r.Notes.Contains(markerNote), stoppingToken);
                    if (alreadyMigrated) continue;

                    var pr = new GestionQ.Domain.Entities.PaymentReceipt
                    {
                        ReceiptNumber = $"OP-{nextOpId:D6}",
                        Date = sp.Date,
                        PaymentDate = sp.Date.Date,
                        Amount = sp.Amount,
                        UnallocatedAmount = sp.PurchaseId.HasValue ? 0m : sp.Amount,
                        Concept = sp.PurchaseId.HasValue
                            ? $"Pago a proveedor (Factura #{sp.PurchaseId})"
                            : "Pago a cuenta corriente de proveedor",
                        SupplierId = sp.SupplierId,
                        PurchaseId = sp.PurchaseId,
                        BranchId = mainBranchId,
                        PaymentMethodId = sp.PaymentMethodId,
                        ReferenceNumber = sp.ReferenceNumber,
                        CheckNumber = sp.CheckNumber,
                        CheckBank = sp.CheckBank,
                        CheckDueDate = sp.CheckDueDate,
                        Notes = string.IsNullOrWhiteSpace(sp.Notes) ? markerNote : $"{sp.Notes} {markerNote}",
                        Status = GestionQ.Domain.Entities.PaymentReceiptStatus.Active
                    };

                    pr.Lines.Add(new GestionQ.Domain.Entities.PaymentReceiptLine
                    {
                        PaymentMethodId = sp.PaymentMethodId,
                        Amount = sp.Amount,
                        ReferenceNumber = sp.ReferenceNumber,
                        CheckNumber = sp.CheckNumber,
                        CheckBank = sp.CheckBank,
                        CheckDueDate = sp.CheckDueDate,
                        CheckStatus = string.IsNullOrWhiteSpace(sp.CheckNumber)
                            ? GestionQ.Domain.Entities.CheckClearingStatus.None
                            : GestionQ.Domain.Entities.CheckClearingStatus.Pending,
                        AffectsCentralCash = false // Los pagos legacy en SupplierPayments nunca descontaron Caja Central
                    });

                    if (sp.PurchaseId.HasValue)
                    {
                        pr.Allocations.Add(new GestionQ.Domain.Entities.PaymentReceiptAllocation
                        {
                            PurchaseId = sp.PurchaseId.Value,
                            AmountApplied = sp.Amount
                        });
                    }

                    dbContext.PaymentReceipts.Add(pr);
                    nextOpId++;
                }
            }

            if (marker == null)
            {
                dbContext.SystemSettings.Add(new GestionQ.Domain.Entities.SystemSetting
                {
                    Key = "PurchasesV2BackfillDone",
                    Value = "true"
                });
            }
            else
            {
                marker.Value = "true";
            }

            await dbContext.SaveChangesAsync(stoppingToken);
        }

        private static async Task EnsureMultiBranchDataAsync(
            ApplicationDbContext dbContext,
            IConfiguration configuration,
            CancellationToken stoppingToken)
        {
            var mainBranch = await dbContext.Branches
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Id)
                .FirstOrDefaultAsync(stoppingToken);

            if (mainBranch == null)
            {
                mainBranch = new GestionQ.Domain.Entities.Branch
                {
                    Code = "SUC-01",
                    Name = "Casa Central",
                    FantasyName = configuration["CompanyInfo:FantasyName"] ?? configuration["CompanyInfo:Name"],
                    BadgeColor = "#3b82f6",
                    Address = configuration["CompanyInfo:Address"],
                    Phone = configuration["CompanyInfo:Phone"],
                    Email = configuration["CompanyInfo:Email"],
                    IsMainBranch = true,
                    IsWarehouseOnly = false,
                    IsActive = true,
                    CreatedAt = DateTime.Now
                };
                dbContext.Branches.Add(mainBranch);
                await dbContext.SaveChangesAsync(stoppingToken);
            }

            int mainBranchId = mainBranch.Id;

            // Backfill legacy records with null BranchId -> Casa Central
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE PointsOfSale SET BranchId = {mainBranchId} WHERE BranchId IS NULL", stoppingToken);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE CashRegisters SET BranchId = {mainBranchId} WHERE BranchId IS NULL", stoppingToken);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Sales SET BranchId = {mainBranchId} WHERE BranchId IS NULL", stoppingToken);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Purchases SET BranchId = {mainBranchId} WHERE BranchId IS NULL", stoppingToken);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE StockMovements SET BranchId = {mainBranchId} WHERE BranchId IS NULL", stoppingToken);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE CentralCashMovements SET BranchId = {mainBranchId} WHERE BranchId IS NULL", stoppingToken);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE ProductPrices SET BranchId = {mainBranchId} WHERE BranchId IS NULL", stoppingToken);

            // Ensure every product has a BranchProduct entry in Casa Central
            var existingMainProductIds = new HashSet<int>(
                await dbContext.BranchProducts
                    .Where(bp => bp.BranchId == mainBranchId)
                    .Select(bp => bp.ProductId)
                    .ToListAsync(stoppingToken));

            var missingProducts = await dbContext.Products
                .Include(p => p.PriceHistory)
                .AsNoTracking()
                .Where(p => !existingMainProductIds.Contains(p.Id))
                .ToListAsync(stoppingToken);

            if (missingProducts.Count > 0)
            {
                var newBranchProducts = missingProducts.Select(p =>
                {
                    var latestPrice = p.PriceHistory
                        .OrderByDescending(ph => ph.UpdateDate)
                        .FirstOrDefault();

                    return new GestionQ.Domain.Entities.BranchProduct
                    {
                        BranchId = mainBranchId,
                        ProductId = p.Id,
                        Stock = p.Stock,
                        MinimumStock = p.MinimumStock,
                        BaseCost = latestPrice?.BaseCost ?? 0m,
                        ProfitMargin = latestPrice?.ProfitMargin ?? 0m,
                        InternalTax = latestPrice?.InternalTax ?? 0m,
                        Price = p.Price,
                        NeedsLabelPrint = p.NeedsLabelPrint,
                        IsActiveInBranch = p.IsActive,
                        LastModified = p.LastModified
                    };
                }).ToList();

                dbContext.BranchProducts.AddRange(newBranchProducts);
                await dbContext.SaveChangesAsync(stoppingToken);
            }
        }

        private static void LogStartupIssue(string message)
        {
            try
            {
                var logPath = Path.Combine(AppContext.BaseDirectory, "GestionQ_StartupLog.txt");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch
            {
                // Nunca fallar por escribir un log
            }
        }
    }
}
