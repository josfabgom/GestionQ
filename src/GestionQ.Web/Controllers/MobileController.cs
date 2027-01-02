using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [AllowAnonymous]
    public class MobileController : Controller
    {
        private const string CookieName = "gq_mobile_token";
        private readonly ApplicationDbContext _context;
        private readonly IStockService _stockService;
        private readonly IAuditService _auditService;

        public MobileController(
            ApplicationDbContext context,
            IStockService stockService,
            IAuditService auditService)
        {
            _context = context;
            _stockService = stockService;
            _auditService = auditService;
        }

        private async Task<string?> GetConfiguredTokenAsync()
        {
            var setting = await _context.SystemSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == "MobileScanner_Token");
            return setting?.Value?.Trim();
        }

        private async Task<bool> IsAuthorizedMobileRequestAsync(string? queryToken = null)
        {
            if (User?.Identity?.IsAuthenticated == true)
                return true;

            string? expected = await GetConfiguredTokenAsync();
            if (string.IsNullOrWhiteSpace(expected))
                return false;

            string? candidate = !string.IsNullOrWhiteSpace(queryToken)
                ? queryToken.Trim()
                : (Request.Headers["X-Mobile-Token"].FirstOrDefault()?.Trim()
                   ?? Request.Cookies[CookieName]?.Trim());

            return !string.IsNullOrWhiteSpace(candidate) &&
                   string.Equals(candidate, expected, StringComparison.OrdinalIgnoreCase);
        }

        private void SetMobileTokenCookie(string token)
        {
            Response.Cookies.Append(CookieName, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Expires = DateTimeOffset.UtcNow.AddDays(30)
            });
        }

        private async Task<int> ResolveBranchIdAsync(int? branchId)
        {
            if (branchId.HasValue && branchId.Value > 0)
            {
                bool exists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == branchId.Value && b.IsActive);
                if (exists) return branchId.Value;
            }

            var main = await _context.Branches
                .AsNoTracking()
                .Where(b => b.IsActive)
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Id)
                .FirstOrDefaultAsync();

            return main?.Id ?? 1;
        }

        [AllowAnonymous]
        public async Task<IActionResult> Scanner(string? token)
        {
            bool authorized = false;
            string? expected = await GetConfiguredTokenAsync();

            if (User?.Identity?.IsAuthenticated == true)
            {
                authorized = true;
            }
            else if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(expected) &&
                     string.Equals(token.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                SetMobileTokenCookie(token.Trim().ToUpperInvariant());
                authorized = true;
            }
            else if (await IsAuthorizedMobileRequestAsync())
            {
                authorized = true;
            }

            ViewBag.IsAuthorized = authorized;
            ViewBag.TokenFromQuery = authorized && !string.IsNullOrWhiteSpace(token) ? token.Trim().ToUpperInvariant() : "";
            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Pair([FromBody] MobilePairRequest req)
        {
            string? expected = await GetConfiguredTokenAsync();
            if (string.IsNullOrWhiteSpace(expected))
            {
                return BadRequest(new { success = false, message = "Generá primero el código QR desde Ajustes Generales en la PC." });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.Token) ||
                !string.Equals(req.Token.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                return Unauthorized(new { success = false, message = "Código de vinculación inválido." });
            }

            SetMobileTokenCookie(req.Token.Trim().ToUpperInvariant());
            return Ok(new { success = true, message = "Dispositivo vinculado correctamente." });
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetBranches()
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            var branches = await _context.Branches
                .AsNoTracking()
                .Where(b => b.IsActive)
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Name)
                .Select(b => new
                {
                    id = b.Id,
                    code = b.Code,
                    name = b.Name,
                    isMain = b.IsMainBranch,
                    badgeColor = b.BadgeColor
                })
                .ToListAsync();

            return Ok(branches);
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> SearchProducts(string q, int? branchId)
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
                return Ok(Array.Empty<object>());

            string term = q.Trim();
            int activeBranchId = await ResolveBranchIdAsync(branchId);

            var products = await _context.Products
                .AsNoTracking()
                .Where(p => p.IsActive && !p.IsDepartment &&
                            (p.Name.Contains(term) ||
                             (p.Barcode != null && p.Barcode.Contains(term)) ||
                             p.InternalCode.ToString() == term))
                .OrderBy(p => p.Name)
                .Take(12)
                .ToListAsync();

            var ids = products.Select(p => p.Id).ToList();
            var bpMap = await _context.BranchProducts
                .AsNoTracking()
                .Where(bp => bp.BranchId == activeBranchId && ids.Contains(bp.ProductId))
                .ToDictionaryAsync(bp => bp.ProductId);

            var result = products.Select(p =>
            {
                bpMap.TryGetValue(p.Id, out var bp);
                return new
                {
                    id = p.Id,
                    name = p.Name,
                    barcode = p.Barcode ?? p.InternalCode.ToString("D5"),
                    internalCode = p.InternalCode,
                    stock = bp?.Stock ?? p.Stock,
                    price = bp?.Price ?? p.Price
                };
            });

            return Ok(result);
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetProduct(string barcode, int? branchId)
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            if (string.IsNullOrWhiteSpace(barcode))
                return BadRequest(new { message = "Código vacío" });

            string clean = barcode.Trim();
            int activeBranchId = await ResolveBranchIdAsync(branchId);

            Product? product = null;
            ProductPresentation? matchedPresentation = null;
            bool isScaleBarcode = false;

            // 1. Búsqueda directa por Barcode o InternalCode
            int.TryParse(clean, out int parsedInternal);
            product = await _context.Products
                .AsNoTracking()
                .Include(p => p.VatRate)
                .Include(p => p.SubCategory)
                    .ThenInclude(sc => sc!.Category)
                .FirstOrDefaultAsync(p => p.Barcode == clean || (parsedInternal > 0 && p.InternalCode == parsedInternal));

            // 2. Si no apareció, buscar por código de barras de Presentación / Bulto
            if (product == null)
            {
                matchedPresentation = await _context.ProductPresentations
                    .AsNoTracking()
                    .Include(pr => pr.Product)
                        .ThenInclude(p => p!.VatRate)
                    .FirstOrDefaultAsync(pr => pr.Barcode == clean);
                product = matchedPresentation?.Product;
            }

            // 3. Si sigue sin aparecer y parece código EAN-13 de balanza (20/21 + 5 dígitos PLU)
            if (product == null && clean.Length == 13 && (clean.StartsWith("20") || clean.StartsWith("21")))
            {
                if (int.TryParse(clean.Substring(2, 5), out int plu) && plu > 0)
                {
                    product = await _context.Products
                        .AsNoTracking()
                        .Include(p => p.VatRate)
                        .FirstOrDefaultAsync(p => p.InternalCode == plu);
                    if (product != null) isScaleBarcode = true;
                }
            }

            if (product == null)
                return NotFound(new { message = $"Producto no encontrado ({clean})", scannedCode = clean });

            var allBranchProducts = await _context.BranchProducts
                .AsNoTracking()
                .Include(bp => bp.Branch)
                .Where(bp => bp.ProductId == product.Id && bp.Branch != null && bp.Branch.IsActive)
                .ToListAsync();

            var currentBp = allBranchProducts.FirstOrDefault(bp => bp.BranchId == activeBranchId);

            decimal effectiveStock = currentBp?.Stock ?? 0m;
            decimal effectivePrice = currentBp?.Price ?? product.Price;
            decimal effectiveCost = currentBp?.BaseCost ?? 0m;
            decimal effectiveMargin = currentBp?.ProfitMargin ?? 0m;
            bool needsLabel = currentBp?.NeedsLabelPrint ?? product.NeedsLabelPrint;

            decimal? presentationPrice = null;
            if (matchedPresentation != null)
            {
                var bpp = await _context.BranchPresentationPrices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.BranchId == activeBranchId && x.ProductPresentationId == matchedPresentation.Id);
                presentationPrice = bpp?.Price ?? matchedPresentation.Price ?? (effectivePrice * matchedPresentation.Quantity);
            }

            var otherBranches = allBranchProducts
                .Where(bp => bp.BranchId != activeBranchId)
                .Select(bp => new
                {
                    branchCode = bp.Branch!.Code,
                    branchName = bp.Branch!.Name,
                    stock = bp.Stock,
                    price = bp.Price
                })
                .ToList();

            return Ok(new
            {
                id = product.Id,
                name = product.Name,
                barcode = product.Barcode,
                internalCode = product.InternalCode,
                isPesable = product.IsPesable,
                vatRate = product.VatRate?.Rate ?? 0m,
                stock = effectiveStock,
                minimumStock = currentBp?.MinimumStock ?? product.MinimumStock,
                price = effectivePrice,
                baseCost = effectiveCost,
                profitMargin = effectiveMargin,
                needsLabelPrint = needsLabel,
                branchId = activeBranchId,
                isScaleBarcode,
                presentation = matchedPresentation == null ? null : new
                {
                    id = matchedPresentation.Id,
                    name = matchedPresentation.Name,
                    quantity = matchedPresentation.Quantity,
                    price = presentationPrice
                },
                otherBranches
            });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> UpdateStock(int id, int? branchId, decimal quantityChange, string? concept, string? operatorName)
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            if (quantityChange == 0m)
                return BadRequest(new { message = "La variación debe ser distinta de 0." });

            int activeBranchId = await ResolveBranchIdAsync(branchId);
            string opLabel = string.IsNullOrWhiteSpace(operatorName) ? (User?.Identity?.Name ?? "Móvil") : operatorName.Trim();
            string finalConcept = string.IsNullOrWhiteSpace(concept)
                ? $"Ajuste Móvil ({opLabel})"
                : $"{concept.Trim()} ({opLabel})";

            var movement = await _stockService.AdjustStockAsync(
                activeBranchId,
                id,
                quantityChange,
                quantityChange >= 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                finalConcept,
                saveChanges: true);

            if (movement == null)
                return NotFound(new { message = "Producto no encontrado" });

            var prodName = await _context.Products.AsNoTracking().Where(p => p.Id == id).Select(p => p.Name).FirstOrDefaultAsync();
            await _auditService.LogAsync(
                "Escáner Móvil",
                "AjusteStock",
                $"{prodName}: {(quantityChange >= 0 ? "+" : "")}{quantityChange:0.##} (Nuevo stock: {movement.NewStock:0.##}) por {opLabel}",
                entityName: "Product",
                entityId: id.ToString(),
                severity: "Info",
                branchId: activeBranchId);

            return Ok(new { newStock = movement.NewStock, message = "Stock actualizado correctamente" });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> SetStock(int id, int? branchId, decimal exactStock, string? concept, string? operatorName)
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            int activeBranchId = await ResolveBranchIdAsync(branchId);
            var bp = await _stockService.GetOrCreateBranchProductAsync(activeBranchId, id);
            decimal delta = Math.Round(exactStock - bp.Stock, 3);

            if (Math.Abs(delta) < 0.0001m)
            {
                return Ok(new { newStock = bp.Stock, message = "El stock ya coincide con la cantidad ingresada." });
            }

            string opLabel = string.IsNullOrWhiteSpace(operatorName) ? (User?.Identity?.Name ?? "Móvil") : operatorName.Trim();
            string finalConcept = string.IsNullOrWhiteSpace(concept)
                ? $"Conteo Físico Móvil ({opLabel})"
                : $"{concept.Trim()} ({opLabel})";

            var movement = await _stockService.AdjustStockAsync(
                activeBranchId,
                id,
                delta,
                delta >= 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                finalConcept,
                saveChanges: true);

            if (movement == null)
                return NotFound(new { message = "Producto no encontrado" });

            var prodName = await _context.Products.AsNoTracking().Where(p => p.Id == id).Select(p => p.Name).FirstOrDefaultAsync();
            await _auditService.LogAsync(
                "Escáner Móvil",
                "FijarStock",
                $"{prodName}: stock fijado en {exactStock:0.##} (dif. {(delta >= 0 ? "+" : "")}{delta:0.##}) por {opLabel}",
                entityName: "Product",
                entityId: id.ToString(),
                severity: "Warning",
                branchId: activeBranchId);

            return Ok(new { newStock = movement.NewStock, delta, message = "Stock exacto aplicado" });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> UpdatePrice(int id, int? branchId, decimal newPrice, bool allBranches = false, string? operatorName = null)
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            if (newPrice <= 0m)
                return BadRequest(new { message = "El precio debe ser mayor a $0." });

            var product = await _context.Products
                .Include(p => p.VatRate)
                .FirstOrDefaultAsync(p => p.Id == id);
            if (product == null)
                return NotFound(new { message = "Producto no encontrado" });

            int activeBranchId = await ResolveBranchIdAsync(branchId);
            var targetBranches = allBranches
                ? await _context.Branches.Where(b => b.IsActive).ToListAsync()
                : await _context.Branches.Where(b => b.Id == activeBranchId).ToListAsync();

            newPrice = Math.Round(newPrice, 2);
            decimal vatMult = 1m + ((product.VatRate?.Rate ?? 0m) / 100m);
            string opLabel = string.IsNullOrWhiteSpace(operatorName) ? (User?.Identity?.Name ?? "Móvil") : operatorName.Trim();
            decimal oldMainPrice = product.Price;
            decimal updatedMargin = 0m;

            foreach (var br in targetBranches)
            {
                var bp = await _stockService.GetOrCreateBranchProductAsync(br.Id, product.Id);
                decimal prevPrice = bp.Price;
                decimal cost = bp.BaseCost;
                decimal internalTax = bp.InternalTax;
                decimal margin = bp.ProfitMargin;

                if (cost > 0m)
                {
                    decimal baseWithVat = cost * vatMult;
                    if (baseWithVat > 0m)
                        margin = Math.Round((((newPrice - internalTax) / baseWithVat) - 1m) * 100m, 2);
                }

                bp.Price = newPrice;
                bp.ProfitMargin = margin;
                bp.NeedsLabelPrint = true;
                bp.LastModified = DateTime.Now;
                if (br.Id == activeBranchId) updatedMargin = margin;

                if (br.IsMainBranch)
                {
                    product.Price = newPrice;
                    product.NeedsLabelPrint = true;
                    if (product.IsPesable) product.SendToScale = true;
                }

                _context.ProductPrices.Add(new ProductPrice
                {
                    ProductId = product.Id,
                    BranchId = br.Id,
                    BaseCost = cost,
                    ProfitMargin = margin,
                    InternalTax = internalTax,
                    FinalPrice = newPrice,
                    UpdateDate = DateTime.Now
                });

                if (Math.Abs(prevPrice - newPrice) >= 0.01m)
                {
                    _context.ProductChangeLogs.Add(new ProductChangeLog
                    {
                        ProductId = product.Id,
                        BranchId = br.Id,
                        ProductName = product.Name,
                        ChangeDescription = $"Escáner Móvil ({opLabel}): ${prevPrice:N2} → ${newPrice:N2}",
                        DateChanged = DateTime.Now
                    });
                }
            }

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Escáner Móvil",
                "CambioPrecio",
                $"{product.Name}: precio actualizado a ${newPrice:N2} ({(allBranches ? "Todas las sucursales" : $"Sucursal #{activeBranchId}")}) por {opLabel}",
                entityName: "Product",
                entityId: product.Id.ToString(),
                details: $"Anterior: ${oldMainPrice:N2}",
                severity: "Info",
                branchId: activeBranchId);

            return Ok(new
            {
                newPrice,
                profitMargin = updatedMargin,
                message = allBranches
                    ? "Precio actualizado en todas las sucursales y marcado para etiqueta"
                    : "Precio actualizado en la sucursal y marcado para etiqueta"
            });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> MarkForLabel(int id, int? branchId)
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            var product = await _context.Products.FindAsync(id);
            if (product == null)
                return NotFound(new { message = "Producto no encontrado" });

            int activeBranchId = await ResolveBranchIdAsync(branchId);
            var branch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == activeBranchId);
            var bp = await _stockService.GetOrCreateBranchProductAsync(activeBranchId, id);

            bp.NeedsLabelPrint = true;
            bp.LastModified = DateTime.Now;
            if (branch?.IsMainBranch == true)
            {
                product.NeedsLabelPrint = true;
            }

            await _context.SaveChangesAsync();
            return Ok(new { message = $"\"{product.Name}\" agregado a la cola de impresión ({branch?.Code ?? "Suc"})." });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> ApplyInventoryBatch([FromBody] MobileInventoryBatchRequest req)
        {
            if (!await IsAuthorizedMobileRequestAsync())
                return Unauthorized(new { message = "Sesión móvil no autorizada." });

            if (req == null || req.Items == null || !req.Items.Any())
                return BadRequest(new { message = "No hay artículos en el conteo." });

            int activeBranchId = await ResolveBranchIdAsync(req.BranchId);
            string opLabel = string.IsNullOrWhiteSpace(req.OperatorName) ? (User?.Identity?.Name ?? "Móvil") : req.OperatorName.Trim();

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                int adjusted = 0;
                foreach (var item in req.Items)
                {
                    if (item.ProductId <= 0) continue;
                    var bp = await _stockService.GetOrCreateBranchProductAsync(activeBranchId, item.ProductId);
                    decimal delta = Math.Round(item.CountedQty - bp.Stock, 3);
                    if (Math.Abs(delta) < 0.0001m) continue;

                    await _stockService.AdjustStockAsync(
                        activeBranchId,
                        item.ProductId,
                        delta,
                        delta >= 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                        $"Inventario Móvil ({opLabel})",
                        saveChanges: false);
                    adjusted++;
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                await _auditService.LogAsync(
                    "Escáner Móvil",
                    "InventarioMasivo",
                    $"Inventario físico móvil aplicado por {opLabel}: {adjusted} producto(s) ajustados de {req.Items.Count} contados.",
                    severity: "Warning",
                    branchId: activeBranchId);

                return Ok(new { success = true, adjustedCount = adjusted, message = $"Inventario aplicado: {adjusted} diferencia(s) ajustada(s)." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return BadRequest(new { success = false, message = "Error al aplicar inventario: " + ex.Message });
            }
        }
    }

    public class MobilePairRequest
    {
        public string Token { get; set; } = string.Empty;
    }

    public class MobileInventoryBatchRequest
    {
        public int? BranchId { get; set; }
        public string? OperatorName { get; set; }
        public List<MobileInventoryItemDto> Items { get; set; } = new();
    }

    public class MobileInventoryItemDto
    {
        public int ProductId { get; set; }
        public decimal CountedQty { get; set; }
    }
}
