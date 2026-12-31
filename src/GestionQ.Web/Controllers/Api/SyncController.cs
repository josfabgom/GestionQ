using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.DTOs;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using System.Collections.Generic;

namespace GestionQ.Web.Controllers.Api
{
    [ApiController]
    [Route("api/[controller]")]
    public class SyncController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly Microsoft.Extensions.Configuration.IConfiguration _config;
        private readonly Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser> _userManager;
        private readonly GestionQ.Web.Services.IArcaAutomationService _arcaAutomation;
        private readonly IStockService _stockService;

        public SyncController(
            ApplicationDbContext context,
            Microsoft.Extensions.Configuration.IConfiguration config,
            Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser> userManager,
            GestionQ.Web.Services.IArcaAutomationService arcaAutomation,
            IStockService stockService)
        {
            _context = context;
            _config = config;
            _userManager = userManager;
            _arcaAutomation = arcaAutomation;
            _stockService = stockService;
        }

        private async Task<int> ResolveMainBranchIdAsync()
        {
            var main = await _context.Branches
                .AsNoTracking()
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Id)
                .FirstOrDefaultAsync();
            return main?.Id ?? 1;
        }

        private async Task<PointOfSale> GetOrCreatePosAsync(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) identifier = "UNKNOWN-POS";
            var pos = await _context.PointsOfSale
                .Include(p => p.Branch)
                .FirstOrDefaultAsync(p => p.PosIdentifier == identifier);
            if (pos != null)
            {
                if (!pos.BranchId.HasValue)
                {
                    pos.BranchId = await ResolveMainBranchIdAsync();
                    await _context.SaveChangesAsync();
                    pos.Branch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == pos.BranchId);
                }
                return pos;
            }

            // Si existe un Punto de Venta activo pre-creado en Gestión Web sin PC vinculada, vincularlo automáticamente
            var unassignedPos = await _context.PointsOfSale
                .Include(p => p.Branch)
                .Where(p => p.IsActive && string.IsNullOrEmpty(p.PosIdentifier))
                .OrderBy(p => p.PosNumber)
                .FirstOrDefaultAsync();

            if (unassignedPos != null)
            {
                unassignedPos.PosIdentifier = identifier;
                if (string.IsNullOrEmpty(unassignedPos.MachineName))
                {
                    unassignedPos.MachineName = identifier;
                }
                if (!unassignedPos.BranchId.HasValue)
                {
                    unassignedPos.BranchId = await ResolveMainBranchIdAsync();
                }
                await _context.SaveChangesAsync();
                unassignedPos.Branch ??= await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == unassignedPos.BranchId);
                return unassignedPos;
            }

            // Buscar el menor número de Punto de Venta libre (1, 2, 3...) para evitar saltos por POS 99/pruebas
            var usedNumbers = new HashSet<int>(await _context.PointsOfSale.AsNoTracking().Select(p => p.PosNumber).ToListAsync());
            int nextPosNumber = 1;
            while (usedNumbers.Contains(nextPosNumber))
            {
                nextPosNumber++;
            }

            int mainBranchId = await ResolveMainBranchIdAsync();
            pos = new PointOfSale
            {
                Name = "Caja " + identifier,
                PosNumber = nextPosNumber,
                PosIdentifier = identifier,
                MachineName = identifier,
                BranchId = mainBranchId,
                IsActive = true,
                SyncOnlyWithStock = true,
                SyncCustomers = true
            };
            _context.PointsOfSale.Add(pos);
            await _context.SaveChangesAsync();
            pos.Branch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == mainBranchId);
            return pos;
        }

        private async Task TrackSyncAsync(PointOfSale pos)
        {
            pos.LastSyncDate = DateTime.Now;
            pos.SyncIpAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
            await _context.SaveChangesAsync();
        }

        [HttpPost("pull")]
        public async Task<ActionResult<SyncPullResponse>> Pull([FromBody] SyncPullRequest request)
        {
            var pos = await GetOrCreatePosAsync(request.PosIdentifier);
            await TrackSyncAsync(pos);

            int branchId = pos.BranchId ?? await ResolveMainBranchIdAsync();
            var branch = pos.Branch ?? await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId);

            // Cargar catálogo maestro + precios/stock de la sucursal de esta Caja POS
            var allProducts = await _context.Products.AsNoTracking().ToListAsync();
            var branchProductMap = await _context.BranchProducts
                .AsNoTracking()
                .Where(bp => bp.BranchId == branchId)
                .ToDictionaryAsync(bp => bp.ProductId);

            var products = new List<ProductSyncDto>();
            foreach (var p in allProducts)
            {
                branchProductMap.TryGetValue(p.Id, out var bp);
                decimal effectivePrice = bp != null ? bp.Price : p.Price;
                decimal effectiveStock = bp != null ? bp.Stock : (branch?.IsMainBranch == true ? p.Stock : 0m);
                bool effectiveActive = p.IsActive && (bp == null || bp.IsActiveInBranch);
                DateTime effectiveLastMod = bp != null && bp.LastModified > p.LastModified ? bp.LastModified : p.LastModified;

                if (request.LastSyncDate.HasValue && effectiveLastMod < request.LastSyncDate.Value)
                {
                    continue;
                }

                if (pos.SyncOnlyWithStock && !((effectivePrice > 0 && effectiveStock > 0) || p.IsDepartment))
                {
                    continue;
                }

                products.Add(new ProductSyncDto
                {
                    Id = p.Id,
                    InternalCode = p.InternalCode,
                    Barcode = p.Barcode,
                    Name = p.Name,
                    Price = effectivePrice,
                    Stock = effectiveStock,
                    IsActive = effectiveActive,
                    LastModified = effectiveLastMod,
                    ImageUrl = p.ImageUrl
                });
            }

            var customers = new List<CustomerSyncDto>();
            if (pos.SyncCustomers)
            {
                customers = await _context.Customers
                    .Include(c => c.TaxCondition)
                    .AsNoTracking()
                    .Select(c => new CustomerSyncDto
                    {
                        Id = c.Id,
                        Name = c.Name,
                        Email = c.Email,
                        Phone = c.Phone,
                        Dni = c.Dni,
                        Cuit = c.Cuit,
                        TaxConditionId = c.TaxConditionId,
                        TaxConditionName = c.TaxCondition != null ? c.TaxCondition.Name : null,
                        Address = c.Address,
                        Locality = c.Locality,
                        IsActive = c.IsActive
                    }).ToListAsync();
            }

            var taxConditions = await _context.TaxConditions
                .AsNoTracking()
                .Where(t => t.IsActive)
                .OrderBy(t => t.Id)
                .Select(t => new TaxConditionSyncDto
                {
                    Id = t.Id,
                    Name = t.Name
                }).ToListAsync();

            var departments = await _context.Departments.AsNoTracking().Select(d => new DepartmentSyncDto
            {
                Id = d.Id,
                Name = d.Name,
                Hotkey = d.Hotkey,
                VirtualProductId = d.VirtualProductId
            }).ToListAsync();
            
            var paymentMethods = await _context.PaymentMethods.AsNoTracking().Select(pm => new PaymentMethodSyncDto
            {
                Id = pm.Id,
                Name = pm.Name,
                IsActive = pm.IsActive,
                DiscountPercentage = pm.DiscountPercentage
            }).ToListAsync();

            var defaultPmSetting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "DefaultPaymentMethodId");
            int? defaultPmId = null;
            if (defaultPmSetting != null && int.TryParse(defaultPmSetting.Value, out int parsedId))
            {
                defaultPmId = parsedId;
            }

            var dniThresholdSetting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "Afip_ConsumerFinalDniThreshold");
            decimal dniThreshold = 0m;
            if (dniThresholdSetting != null)
            {
                decimal.TryParse(dniThresholdSetting.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out dniThreshold);
            }

            var afipCuitSetting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "Afip_Cuit");
            string resolvedCuit = !string.IsNullOrWhiteSpace(afipCuitSetting?.Value)
                ? afipCuitSetting.Value
                : (_config["CompanyInfo:Cuit"] ?? string.Empty);

            var companyInfo = new CompanyInfoSyncDto
            {
                Name = _config["CompanyInfo:Name"] ?? "GestionQ",
                FantasyName = !string.IsNullOrWhiteSpace(branch?.FantasyName)
                    ? branch.FantasyName
                    : (!string.IsNullOrWhiteSpace(branch?.Name)
                        ? $"{_config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ"} - {branch.Name}"
                        : (_config["CompanyInfo:FantasyName"] ?? string.Empty)),
                Cuit = resolvedCuit,
                Address = !string.IsNullOrWhiteSpace(branch?.Address) ? branch.Address : (_config["CompanyInfo:Address"] ?? string.Empty),
                Phone = !string.IsNullOrWhiteSpace(branch?.Phone) ? branch.Phone : (_config["CompanyInfo:Phone"] ?? string.Empty),
                Email = !string.IsNullOrWhiteSpace(branch?.Email) ? branch.Email : (_config["CompanyInfo:Email"] ?? string.Empty),
                TaxCondition = _config["CompanyInfo:TaxCondition"] ?? string.Empty,
                IIBB = _config["CompanyInfo:IIBB"] ?? string.Empty,
                StartOfActivities = _config["CompanyInfo:StartOfActivities"] ?? string.Empty,
                LogoUrl = "/images/logo.png",
                DefaultPaymentMethodId = defaultPmId,
                ConsumerFinalDniThreshold = dniThreshold
            };

            var activePromos = await _context.PromotionRules
                .Include(p => p.Products)
                .ThenInclude(p => p.Product)
                .Where(p => p.IsActive)
                .Select(p => new PromotionSyncDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    Details = p.Type == GestionQ.Domain.Entities.PromotionType.Percentage ? $"Descuento: {p.Value}%" :
                              p.Type == GestionQ.Domain.Entities.PromotionType.FixedAmount ? $"Descuento: ${p.Value}" :
                              p.Type == GestionQ.Domain.Entities.PromotionType.XForY ? $"Lleva {p.BuyQuantity} Paga {p.PayQuantity}" :
                              $"Volumen: {p.Value}",
                    // We append the products string to Details
                })
                .ToListAsync();
            
            // Re-fetch to format details locally (EF Core string.Join limitation workaround)
            var activePromosEntities = await _context.PromotionRules.Include(p => p.Products).ThenInclude(p => p.Product).Where(p => p.IsActive).ToListAsync();
            var activePromosResult = activePromosEntities.Select(p => new PromotionSyncDto {
                Id = p.Id,
                Name = "• " + p.Name,
                Details = (p.Type == GestionQ.Domain.Entities.PromotionType.Percentage ? $"Descuento: {p.Value}%" :
                           p.Type == GestionQ.Domain.Entities.PromotionType.FixedAmount ? $"Descuento: ${p.Value}" :
                           p.Type == GestionQ.Domain.Entities.PromotionType.XForY ? $"Lleva {p.BuyQuantity} Paga {p.PayQuantity}" :
                           $"Volumen: {p.Value}") + "\r\nProductos aplicables:\r\n" + string.Join("\r\n", p.Products.Select(pr => "- " + pr.Product?.Name)) + 
                           $"\r\nVálido hasta: {(p.EndDate.HasValue ? p.EndDate.Value.ToString("dd/MM/yyyy") : "Sin límite")}",
                Type = p.Type.ToString(),
                Value = p.Value,
                BuyQuantity = p.BuyQuantity,
                PayQuantity = p.PayQuantity,
                ProductIds = p.Products.Select(pr => pr.ProductId).ToList()
            }).ToList();

            var posUsers = new List<PosUserSyncDto>();
            var allUsers = await _userManager.Users.ToListAsync();
            var userBranchesLookup = await _context.UserBranches
                .AsNoTracking()
                .GroupBy(ub => ub.UserId)
                .ToDictionaryAsync(g => g.Key, g => g.Select(x => x.BranchId).ToHashSet());

            foreach (var user in allUsers)
            {
                var roles = await _userManager.GetRolesAsync(user);
                if (roles.Contains("Cajero") || roles.Contains("Vendedor") || roles.Contains("Admin"))
                {
                    bool isAdmin = roles.Contains("Admin");
                    if (!isAdmin && userBranchesLookup.TryGetValue(user.Id, out var allowedBranches) && allowedBranches.Count > 0 && !allowedBranches.Contains(branchId))
                    {
                        continue; // Usuario restringido a otra sucursal
                    }

                    var claims = await _userManager.GetClaimsAsync(user);
                    var pinClaim = claims.FirstOrDefault(c => c.Type == "UserPin");
                    var fullNameClaim = claims.FirstOrDefault(c => c.Type == "FullName");
                    if (pinClaim != null)
                    {
                        posUsers.Add(new PosUserSyncDto
                        {
                            Id = user.Id,
                            UserName = user.UserName ?? string.Empty,
                            FullName = fullNameClaim?.Value ?? user.UserName ?? string.Empty,
                            Pin = pinClaim.Value
                        });
                    }
                }
            }

            var branchPresMap = await _context.BranchPresentationPrices
                .AsNoTracking()
                .Where(bpp => bpp.BranchId == branchId)
                .ToDictionaryAsync(bpp => bpp.ProductPresentationId);

            var rawPresentations = await _context.ProductPresentations.AsNoTracking()
                .Where(p => p.IsActive)
                .ToListAsync();

            var presentations = rawPresentations.Select(p =>
            {
                branchPresMap.TryGetValue(p.Id, out var bpp);
                return new ProductPresentationSyncDto
                {
                    Id = p.Id,
                    ProductId = p.ProductId,
                    Name = p.Name,
                    Barcode = p.Barcode,
                    Quantity = p.Quantity,
                    Price = bpp?.Price ?? p.Price,
                    ProfitMargin = bpp?.ProfitMargin ?? p.ProfitMargin,
                    IsBulk = p.IsBulk,
                    IsActive = p.IsActive
                };
            }).ToList();

            return Ok(new SyncPullResponse { 
                Products = products,
                ProductPresentations = presentations,
                Customers = customers,
                Departments = departments,
                PaymentMethods = paymentMethods,
                CompanyInfo = companyInfo,
                ActivePromotions = activePromosResult,
                Users = posUsers,
                TaxConditions = taxConditions,
                PosNumber = pos.PosNumber,
                PosName = pos.Name,
                PrintCopies = pos.PrintCopies > 0 ? pos.PrintCopies : 1,
                BranchId = branch?.Id ?? branchId,
                BranchCode = branch?.Code,
                BranchName = branch?.Name
            });
        }

        private async Task<int> GetOrCreateDeletedFallbackProductIdAsync()
        {
            var fallback = await _context.Products.FirstOrDefaultAsync(p => p.Barcode == "DELETED-POS-SYNC");
            if (fallback == null)
            {
                fallback = new Product
                {
                    InternalCode = 0,
                    Barcode = "DELETED-POS-SYNC",
                    Name = "Producto Eliminado (Sync POS)",
                    Price = 0,
                    Stock = 0,
                    IsDepartment = false,
                    IsActive = false,
                    CreationDate = DateTime.Now,
                    LastModified = DateTime.Now
                };
                _context.Products.Add(fallback);
                await _context.SaveChangesAsync();
            }
            return fallback.Id;
        }

        [HttpPost("push")]
        public async Task<IActionResult> Push([FromBody] SyncPushRequest request)
        {
            try
            {
            var pos = await GetOrCreatePosAsync(request.PosIdentifier);
            await TrackSyncAsync(pos);
            int pushBranchId = pos.BranchId ?? await ResolveMainBranchIdAsync();

            var validUserIds = new HashSet<string>(await _userManager.Users.AsNoTracking().Select(u => u.Id).ToListAsync());
            string fallbackUserId = (await _userManager.FindByEmailAsync("admin@gestionq.com"))?.Id
                ?? validUserIds.FirstOrDefault()
                ?? string.Empty;

            foreach (var regDto in request.OfflineCashRegisters)
            {
                string safeRegUserId = (!string.IsNullOrEmpty(regDto.UserId) && validUserIds.Contains(regDto.UserId))
                    ? regDto.UserId
                    : fallbackUserId;

                var existingRegister = await _context.CashRegisters.FirstOrDefaultAsync(c => c.GlobalId == regDto.GlobalId);

                if (existingRegister == null)
                {
                    // If opening a new register, ensure no zombies exist for this POS!
                    if (regDto.ClosingDate == null)
                    {
                        var zombies = await _context.CashRegisters
                            .Where(c => c.PointOfSaleId == pos.Id && c.ClosingDate == null)
                            .ToListAsync();
                        
                        foreach (var zombie in zombies)
                        {
                            zombie.ClosingDate = DateTime.Now;
                            zombie.ExpectedCashBalance = zombie.InitialBalance; // Simplification for force close
                        }
                    }

                    existingRegister = new CashRegister
                    {
                        GlobalId = regDto.GlobalId,
                        UserId = safeRegUserId,
                        PointOfSaleId = pos.Id,
                        BranchId = pushBranchId,
                        OpeningDate = regDto.OpeningDate,
                        ClosingDate = regDto.ClosingDate,
                        InitialBalance = regDto.InitialBalance,
                        FinalCashBalance = regDto.FinalCashBalance
                    };
                    _context.CashRegisters.Add(existingRegister);
                }
                else
                {
                    existingRegister.ClosingDate = regDto.ClosingDate;
                    if (regDto.FinalCashBalance > 0 || regDto.ClosingDate != null)
                        existingRegister.FinalCashBalance = regDto.FinalCashBalance;
                }
                
                await _context.SaveChangesAsync();
            }

            // Process New or Updated Customers from POS
            var allServerTaxConditions = await _context.TaxConditions.AsNoTracking().Where(t => t.IsActive).ToListAsync();
            var validTaxConditionIds = new HashSet<int>(allServerTaxConditions.Select(t => t.Id));
            foreach (var custDto in request.NewCustomers)
            {
                string cleanDni = new string((custDto.Dni ?? string.Empty).Where(char.IsDigit).ToArray());
                string cleanCuit = new string((custDto.Cuit ?? string.Empty).Where(char.IsDigit).ToArray());
                if (string.IsNullOrWhiteSpace(cleanCuit) && cleanDni.Length == 11)
                {
                    cleanCuit = cleanDni;
                    cleanDni = string.Empty;
                }
                if (string.IsNullOrWhiteSpace(cleanDni) && string.IsNullOrWhiteSpace(cleanCuit)) continue;

                int? resolvedTaxCondId = (custDto.TaxConditionId.HasValue && validTaxConditionIds.Contains(custDto.TaxConditionId.Value))
                    ? custDto.TaxConditionId.Value
                    : null;
                if (!resolvedTaxCondId.HasValue && !string.IsNullOrWhiteSpace(custDto.TaxConditionName))
                {
                    string targetName = custDto.TaxConditionName.ToLower();
                    resolvedTaxCondId = allServerTaxConditions.FirstOrDefault(t =>
                        t.Name.ToLower().Contains(targetName) ||
                        (targetName.Contains("inscripto") && t.Name.ToLower().Contains("inscripto")) ||
                        (targetName.Contains("monotribut") && t.Name.ToLower().Contains("monotribut")) ||
                        (targetName.Contains("exento") && t.Name.ToLower().Contains("exento")) ||
                        (targetName.Contains("final") && t.Name.ToLower().Contains("final")))?.Id;
                }

                var existingCust = await _context.Customers.FirstOrDefaultAsync(c =>
                    (!string.IsNullOrWhiteSpace(cleanCuit) &&
                        ((c.Cuit != null && c.Cuit.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanCuit) ||
                         (c.Dni != null && c.Dni.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanCuit)))
                    || (!string.IsNullOrWhiteSpace(cleanDni) &&
                        ((c.Dni != null && c.Dni.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanDni) ||
                         (c.Cuit != null && c.Cuit.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanDni))));

                if (existingCust == null)
                {
                    _context.Customers.Add(new Customer
                    {
                        Name = custDto.Name,
                        Dni = string.IsNullOrWhiteSpace(cleanDni) ? null : cleanDni,
                        Cuit = string.IsNullOrWhiteSpace(cleanCuit) ? null : cleanCuit,
                        Email = custDto.Email,
                        Phone = custDto.Phone,
                        Address = custDto.Address,
                        Locality = custDto.Locality,
                        TaxConditionId = resolvedTaxCondId,
                        IsActive = true
                    });
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(custDto.Name)) existingCust.Name = custDto.Name;
                    if (!string.IsNullOrWhiteSpace(cleanCuit)) existingCust.Cuit = cleanCuit;
                    if (!string.IsNullOrWhiteSpace(cleanDni)) existingCust.Dni = cleanDni;
                    if (!string.IsNullOrWhiteSpace(custDto.Email)) existingCust.Email = custDto.Email;
                    if (!string.IsNullOrWhiteSpace(custDto.Phone)) existingCust.Phone = custDto.Phone;
                    if (!string.IsNullOrWhiteSpace(custDto.Address)) existingCust.Address = custDto.Address;
                    if (!string.IsNullOrWhiteSpace(custDto.Locality)) existingCust.Locality = custDto.Locality;
                    if (resolvedTaxCondId.HasValue) existingCust.TaxConditionId = resolvedTaxCondId;
                }
            }
            await _context.SaveChangesAsync(); // Save so we can get IDs for sales

            // Pre-cargar IDs válidos para evitar errores de Foreign Key (HTTP 500) por registros eliminados
            var validProductIds = new HashSet<int>(await _context.Products.AsNoTracking().Select(p => p.Id).ToListAsync());
            var validPresentationIds = new HashSet<int>(await _context.ProductPresentations.AsNoTracking().Select(p => p.Id).ToListAsync());
            var validRegisterIds = new HashSet<int>(await _context.CashRegisters.AsNoTracking().Select(c => c.Id).ToListAsync());
            var paymentMethodsList = await _context.PaymentMethods.AsNoTracking().Select(pm => new { pm.Id, pm.Name }).ToListAsync();
            var validPaymentMethodIds = new HashSet<int>(paymentMethodsList.Select(pm => pm.Id));
            int fallbackPaymentMethodId = paymentMethodsList.FirstOrDefault(pm => pm.Name == "Efectivo")?.Id
                ?? paymentMethodsList.FirstOrDefault()?.Id
                ?? 1;
            int? deletedFallbackProductId = null;

            // Process Sales
            var cancelledSaleIdsForNc = new List<int>();
            _context.IgnoreStockChangesForLogging = true;
            foreach (var saleDto in request.Sales)
            {
                var existingSale = await _context.Sales
                    .Include(s => s.Items)
                    .Include(s => s.ElectronicInvoice)
                    .FirstOrDefaultAsync(s => s.GlobalId == saleDto.GlobalId);
                if (existingSale != null)
                {
                    bool saleUpdated = false;
                    if (!existingSale.IsCancelled && !saleDto.IsCancelled)
                    {
                        if (saleDto.RequestElectronicInvoice && !existingSale.RequestElectronicInvoice)
                        {
                            existingSale.RequestElectronicInvoice = true;
                            saleUpdated = true;
                        }
                        if (!string.IsNullOrWhiteSpace(saleDto.CustomerDni))
                        {
                            string cleanCustDoc = new string(saleDto.CustomerDni.Where(char.IsDigit).ToArray());
                            var matchedCust = await _context.Customers.FirstOrDefaultAsync(c =>
                                c.Cuit == saleDto.CustomerDni || c.Dni == saleDto.CustomerDni ||
                                (!string.IsNullOrEmpty(cleanCustDoc) && (c.Cuit == cleanCustDoc || c.Dni == cleanCustDoc)));
                            if (matchedCust != null && existingSale.CustomerId != matchedCust.Id)
                            {
                                existingSale.CustomerId = matchedCust.Id;
                                saleUpdated = true;
                            }
                        }
                    }

                    if (saleDto.IsCancelled && !existingSale.IsCancelled)
                    {
                        existingSale.IsCancelled = true;
                        existingSale.CancellationDate = saleDto.CancellationDate ?? DateTime.Now;
                        saleUpdated = true;
                        if (existingSale.ElectronicInvoice != null)
                        {
                            cancelledSaleIdsForNc.Add(existingSale.Id);
                        }

                        // Reverse stock in the sale's branch
                        int reverseBranchId = existingSale.BranchId ?? pushBranchId;
                        foreach (var item in existingSale.Items)
                        {
                            var product = await _context.Products.FindAsync(item.ProductId);
                            if (product != null && !product.IsDepartment)
                            {
                                await _stockService.AdjustStockAsync(
                                    reverseBranchId,
                                    product.Id,
                                    item.Quantity,
                                    MovementType.Return,
                                    $"Anulación de Venta (Sincronización POS) de {item.Quantity} un.",
                                    saleId: existingSale.Id,
                                    saveChanges: false);
                            }
                        }
                    }

                    if (saleUpdated)
                    {
                        _context.Sales.Update(existingSale);
                    }
                    continue;
                }

                int? customerId = null;
                if (!string.IsNullOrEmpty(saleDto.CustomerDni))
                {
                    var cust = await _context.Customers.FirstOrDefaultAsync(c => c.Dni == saleDto.CustomerDni || c.Cuit == saleDto.CustomerDni);
                    if (cust != null) customerId = cust.Id;
                }

                var saleItems = new List<SaleItem>();
                foreach (var i in saleDto.Items)
                {
                    int resolvedProductId = i.ProductId;
                    string? customName = null;
                    if (!validProductIds.Contains(resolvedProductId))
                    {
                        deletedFallbackProductId ??= await GetOrCreateDeletedFallbackProductIdAsync();
                        validProductIds.Add(deletedFallbackProductId.Value);
                        resolvedProductId = deletedFallbackProductId.Value;
                        customName = $"Producto eliminado (ID #{i.ProductId})";
                    }

                    saleItems.Add(new SaleItem
                    {
                        ProductId = resolvedProductId,
                        PresentationId = (i.PresentationId.HasValue && validPresentationIds.Contains(i.PresentationId.Value)) ? i.PresentationId : null,
                        Quantity = i.Quantity,
                        UnitPrice = i.UnitPrice,
                        DiscountAmount = i.DiscountAmount,
                        CustomName = customName
                    });
                }

                string? safeSaleUserId = (!string.IsNullOrEmpty(saleDto.UserId) && validUserIds.Contains(saleDto.UserId))
                    ? saleDto.UserId
                    : (string.IsNullOrEmpty(fallbackUserId) ? null : fallbackUserId);

                var sale = new Sale
                {
                    GlobalId = saleDto.GlobalId,
                    PosTicketNumber = saleDto.PosTicketNumber,
                    Date = saleDto.Date,
                    TotalAmount = saleDto.TotalAmount,
                    SubTotal = saleDto.SubTotal,
                    DiscountAmount = saleDto.DiscountAmount,
                    PaymentDiscountAmount = saleDto.PaymentDiscountAmount,
                    UserId = safeSaleUserId,
                    CashRegisterId = null, // We will assign it below based on GlobalId
                    CustomerId = customerId,
                    PointOfSaleId = pos.Id,
                    BranchId = pushBranchId,
                    IsSynced = true,
                    SyncedAt = DateTime.Now,
                    RequestElectronicInvoice = saleDto.RequestElectronicInvoice,
                    IsCancelled = saleDto.IsCancelled,
                    CancellationDate = saleDto.CancellationDate,
                    Items = saleItems,
                    Payments = saleDto.Payments.Select(p => new SalePayment
                    {
                        PaymentMethodId = validPaymentMethodIds.Contains(p.PaymentMethodId) ? p.PaymentMethodId : fallbackPaymentMethodId,
                        Amount = p.Amount,
                        TransactionReference = p.TransactionReference
                    }).ToList()
                };

                if (saleDto.OfflineCashRegisterGlobalId.HasValue)
                {
                    var targetRegister = await _context.CashRegisters.FirstOrDefaultAsync(c => c.GlobalId == saleDto.OfflineCashRegisterGlobalId.Value);
                    if (targetRegister != null)
                    {
                        sale.CashRegisterId = targetRegister.Id;
                    }
                }
                else if (saleDto.CashRegisterId.HasValue && validRegisterIds.Contains(saleDto.CashRegisterId.Value))
                {
                    sale.CashRegisterId = saleDto.CashRegisterId.Value;
                }

                _context.Sales.Add(sale);

                if (!saleDto.IsCancelled)
                {
                    foreach (var item in saleDto.Items)
                    {
                        var product = await _context.Products.FindAsync(item.ProductId);
                        if (product != null && !product.IsDepartment && product.Barcode != "DELETED-POS-SYNC")
                        {
                            await _stockService.AdjustStockAsync(
                                pushBranchId,
                                product.Id,
                                -item.Quantity,
                                MovementType.Sale,
                                $"Venta offline (Caja POS {pos.Branch?.Code ?? pos.Name}) de {item.Quantity} un.",
                                saveChanges: false);
                        }
                    }
                }
            }

            foreach (var movDto in request.Movements)
            {
                var exists = await _context.CashRegisterMovements.AnyAsync(m => m.GlobalId == movDto.GlobalId);
                if (exists) continue;

                int? resolvedRegisterId = null;
                if (movDto.OfflineCashRegisterGlobalId.HasValue)
                {
                    var targetRegister = await _context.CashRegisters.FirstOrDefaultAsync(c => c.GlobalId == movDto.OfflineCashRegisterGlobalId.Value);
                    if (targetRegister != null)
                    {
                        resolvedRegisterId = targetRegister.Id;
                    }
                }
                else if (movDto.CashRegisterId.HasValue && validRegisterIds.Contains(movDto.CashRegisterId.Value))
                {
                    resolvedRegisterId = movDto.CashRegisterId.Value;
                }

                if (!resolvedRegisterId.HasValue)
                {
                    var fallbackRegister = await _context.CashRegisters
                        .Where(c => c.PointOfSaleId == pos.Id)
                        .OrderByDescending(c => c.OpeningDate)
                        .FirstOrDefaultAsync()
                        ?? await _context.CashRegisters.OrderByDescending(c => c.OpeningDate).FirstOrDefaultAsync();

                    resolvedRegisterId = fallbackRegister?.Id;
                }

                if (!resolvedRegisterId.HasValue) continue;

                var movement = new CashRegisterMovement
                {
                    GlobalId = movDto.GlobalId,
                    Amount = movDto.Amount,
                    Type = movDto.Type,
                    Description = movDto.Description,
                    Date = movDto.Date,
                    CashRegisterId = resolvedRegisterId.Value,
                    IsSynced = true,
                    SyncedAt = DateTime.Now
                };
                
                _context.CashRegisterMovements.Add(movement);
            }

            await _context.SaveChangesAsync();

            foreach (var regDto in request.OfflineCashRegisters.Where(r => r.ClosingDate != null))
            {
                var register = await _context.CashRegisters
                    .Include(c => c.Movements)
                    .Include(c => c.Sales).ThenInclude(s => s.Payments).ThenInclude(p => p.PaymentMethod)
                    .FirstOrDefaultAsync(c => c.GlobalId == regDto.GlobalId);

                if (register != null)
                {
                    register.ClosingDate = regDto.ClosingDate;
                    register.FinalCashBalance = regDto.FinalCashBalance;

                    decimal totalEfectivoVentas = register.Sales.Where(s => !s.IsCancelled)
                        .SelectMany(s => s.Payments)
                        .Where(p => p.PaymentMethod != null && p.PaymentMethod.Name == "Efectivo")
                        .Sum(p => p.Amount);

                    decimal totalIngresos = register.Movements
                        .Where(m => m.Type == "Ingreso")
                        .Sum(m => m.Amount);

                    decimal totalEgresos = register.Movements
                        .Where(m => m.Type == "Egreso")
                        .Sum(m => m.Amount);

                    register.ExpectedCashBalance = register.InitialBalance + totalEfectivoVentas + totalIngresos - totalEgresos;
                    register.Difference = regDto.FinalCashBalance - register.ExpectedCashBalance;

                    _context.CashRegisters.Update(register);
                    
                    // --- INTEGRACIÃ“N CAJA CENTRAL ---
                    var alreadySynced = await _context.CentralCashMovements.AnyAsync(m => m.SourceCashRegisterId == register.Id);
                    if (!alreadySynced)
                    {
                        decimal netoEfectivo = (register.FinalCashBalance ?? 0m) - register.InitialBalance;
                        if (netoEfectivo > 0)
                        {
                            _context.CentralCashMovements.Add(new CentralCashMovement
                            {
                                Date = DateTime.Now,
                                Type = "Ingreso",
                                Amount = netoEfectivo,
                                Concept = $"Rendición Caja POS #{register.Id} - Efectivo",
                                UserId = register.UserId,
                                SourceCashRegisterId = register.Id
                            });
                        }
                        else if (netoEfectivo < 0)
                        {
                            _context.CentralCashMovements.Add(new CentralCashMovement
                            {
                                Date = DateTime.Now,
                                Type = "Egreso",
                                Amount = Math.Abs(netoEfectivo),
                                Concept = $"Faltante/Retiro Caja POS #{register.Id} - Efectivo",
                                UserId = register.UserId,
                                SourceCashRegisterId = register.Id
                            });
                        }

                        var otrosPagos = register.Sales.Where(s => !s.IsCancelled)
                            .SelectMany(s => s.Payments)
                            .Where(p => p.PaymentMethod != null && p.PaymentMethod.Name != "Efectivo")
                            .GroupBy(p => p.PaymentMethod!.Name)
                            .Select(g => new { Metodo = g.Key, Total = g.Sum(x => x.Amount) })
                            .Where(g => g.Total > 0)
                            .ToList();

                        foreach (var pago in otrosPagos)
                        {
                            _context.CentralCashMovements.Add(new CentralCashMovement
                            {
                                Date = DateTime.Now,
                                Type = "Ingreso",
                                Amount = pago.Total,
                                Concept = $"Rendición Caja POS #{register.Id} - {pago.Metodo}",
                                UserId = register.UserId,
                                SourceCashRegisterId = register.Id
                            });
                        }
                    }
                }
            }
            await _context.SaveChangesAsync();

            // Emitir Nota de Crédito automática en ARCA para ventas facturadas que fueron anuladas desde la POS
            foreach (var cancelledSaleId in cancelledSaleIdsForNc)
            {
                try
                {
                    await _arcaAutomation.EmitCreditNoteForCancelledSaleAsync(cancelledSaleId);
                }
                catch
                {
                    // Si falla ARCA ahora, ArcaRetryBackgroundService lo reintentará automáticamente
                }
            }

            return Ok(new SyncPushResponse { Success = true });
            }
            catch (Exception ex)
            {
                var detail = ex.InnerException?.InnerException?.Message ?? ex.InnerException?.Message ?? ex.Message;
                return StatusCode(500, new { error = detail });
            }
        }
    }
}



