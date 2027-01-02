using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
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
    public class MobileController : Controller
    {
        private const string DeviceCookieName = "gq_mobile_device_token";
        private readonly ApplicationDbContext _context;
        private readonly IStockService _stockService;
        private readonly IAuditService _auditService;
        private readonly IBarcodeLookupService _barcodeLookup;
        private readonly IWebHostEnvironment _env;

        public MobileController(
            ApplicationDbContext context,
            IStockService stockService,
            IAuditService auditService,
            IBarcodeLookupService barcodeLookup,
            IWebHostEnvironment env)
        {
            _context = context;
            _stockService = stockService;
            _auditService = auditService;
            _barcodeLookup = barcodeLookup;
            _env = env;
        }

        private async Task<string?> GetMasterPairingTokenAsync()
        {
            var setting = await _context.SystemSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == "MobileScanner_Token");
            return setting?.Value?.Trim();
        }

        private string? ExtractDeviceToken() =>
            Request.Headers["X-Mobile-Device-Token"].FirstOrDefault()?.Trim()
            ?? Request.Cookies[DeviceCookieName]?.Trim();

        private void SetDeviceTokenCookie(string deviceToken)
        {
            Response.Cookies.Append(DeviceCookieName, deviceToken, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Expires = DateTimeOffset.UtcNow.AddDays(90)
            });
        }

        private string GetClientIp()
        {
            var fwd = Request.Headers["X-Forwarded-For"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fwd))
                return fwd.Split(',')[0].Trim();
            return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "-";
        }

        private string ParseFriendlyDeviceModel()
        {
            string ua = Request.Headers["User-Agent"].FirstOrDefault() ?? "";
            if (string.IsNullOrWhiteSpace(ua)) return "Dispositivo Móvil";

            string os = ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ? "iPhone"
                : ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iPad"
                : ua.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android"
                : ua.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows PC"
                : ua.Contains("Mac OS", StringComparison.OrdinalIgnoreCase) ? "Mac"
                : "Móvil";

            string browser = ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ? "Edge"
                : ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) || ua.Contains("CriOS", StringComparison.OrdinalIgnoreCase) ? "Chrome"
                : ua.Contains("Firefox/", StringComparison.OrdinalIgnoreCase) ? "Firefox"
                : ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase) ? "Safari"
                : "Web";

            return $"{os} · {browser}";
        }

        private static string GenerateDeviceToken()
        {
            byte[] bytes = RandomNumberGenerator.GetBytes(24);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        private async Task<(bool Authorized, bool Blocked, MobileDevice? Device)> ResolveAuthorizedDeviceAsync(bool touchLastSeen = true)
        {
            string? devToken = ExtractDeviceToken();
            if (!string.IsNullOrWhiteSpace(devToken))
            {
                var device = await _context.MobileDevices
                    .Include(d => d.Branch)
                    .FirstOrDefaultAsync(d => d.DeviceToken == devToken);

                if (device != null)
                {
                    if (device.IsBlocked)
                        return (false, true, device);

                    if (touchLastSeen)
                    {
                        device.LastSeenAt = DateTime.Now;
                        device.LastIpAddress = GetClientIp();
                        await _context.SaveChangesAsync();
                    }
                    return (true, false, device);
                }
            }

            // Si un usuario de backoffice está logueado en la PC/celular, permitir acceso directo con permisos completos
            if (User?.Identity?.IsAuthenticated == true)
                return (true, false, null);

            return (false, false, null);
        }

        private async Task<MobileDevice> CreateDeviceAsync(string? operatorName, string? customName = null)
        {
            int defaultBranchId = await ResolveBranchIdAsync(null);
            int count = await _context.MobileDevices.CountAsync();
            string model = ParseFriendlyDeviceModel();
            string alias = !string.IsNullOrWhiteSpace(customName)
                ? customName.Trim()
                : (!string.IsNullOrWhiteSpace(operatorName) ? $"Celular {operatorName.Trim()}" : $"Escáner #{count + 1}");

            var dev = new MobileDevice
            {
                DeviceToken = GenerateDeviceToken(),
                Name = alias,
                OperatorName = string.IsNullOrWhiteSpace(operatorName) ? null : operatorName.Trim(),
                DeviceModel = model,
                BranchId = defaultBranchId,
                LockBranch = false,
                CanAdjustStock = true,
                CanUpdatePrices = true,
                CanPrintLabels = true,
                IsBlocked = false,
                PairedAt = DateTime.Now,
                LastSeenAt = DateTime.Now,
                LastIpAddress = GetClientIp(),
                ScansCount = 0
            };

            _context.MobileDevices.Add(dev);
            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Escáner Móvil",
                "VincularDispositivo",
                $"Nuevo dispositivo vinculado: {dev.Name} ({dev.DeviceModel}) desde IP {dev.LastIpAddress}",
                entityName: "MobileDevice",
                entityId: dev.Id.ToString(),
                severity: "Info",
                branchId: defaultBranchId);

            return dev;
        }

        private async Task<int> ResolveBranchIdAsync(int? requestedBranchId, MobileDevice? device = null)
        {
            if (device != null && device.LockBranch && device.BranchId.HasValue)
                return device.BranchId.Value;

            if (requestedBranchId.HasValue && requestedBranchId.Value > 0)
            {
                bool exists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == requestedBranchId.Value && b.IsActive);
                if (exists)
                {
                    if (device != null && !device.LockBranch && device.BranchId != requestedBranchId.Value)
                    {
                        device.BranchId = requestedBranchId.Value;
                        await _context.SaveChangesAsync();
                    }
                    return requestedBranchId.Value;
                }
            }

            if (device?.BranchId.HasValue == true)
                return device.BranchId.Value;

            var main = await _context.Branches
                .AsNoTracking()
                .Where(b => b.IsActive)
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Id)
                .FirstOrDefaultAsync();

            return main?.Id ?? 1;
        }

        // ==================== VISTA Y ENDPOINTS MÓVILES ====================

        [AllowAnonymous]
        public async Task<IActionResult> Scanner(string? token)
        {
            var (authorized, blocked, existingDevice) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            string issuedDeviceToken = existingDevice?.DeviceToken ?? "";

            if (!authorized && !blocked && !string.IsNullOrWhiteSpace(token))
            {
                string? masterToken = await GetMasterPairingTokenAsync();
                if (!string.IsNullOrWhiteSpace(masterToken) &&
                    string.Equals(token.Trim(), masterToken, StringComparison.OrdinalIgnoreCase))
                {
                    var newDevice = await CreateDeviceAsync(null);
                    SetDeviceTokenCookie(newDevice.DeviceToken);
                    issuedDeviceToken = newDevice.DeviceToken;
                    authorized = true;
                }
            }

            ViewBag.IsAuthorized = authorized;
            ViewBag.IsBlocked = blocked;
            ViewBag.IssuedDeviceToken = issuedDeviceToken;
            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Pair([FromBody] MobilePairRequest req)
        {
            if (req == null)
                return BadRequest(new { success = false, message = "Solicitud inválida." });

            // 1. Si envía un deviceToken previo, validarlo
            if (!string.IsNullOrWhiteSpace(req.DeviceToken))
            {
                var existing = await _context.MobileDevices.FirstOrDefaultAsync(d => d.DeviceToken == req.DeviceToken.Trim());
                if (existing != null)
                {
                    if (existing.IsBlocked)
                        return Unauthorized(new { success = false, blocked = true, message = "Este dispositivo fue bloqueado por el administrador." });

                    existing.LastSeenAt = DateTime.Now;
                    existing.LastIpAddress = GetClientIp();
                    if (!string.IsNullOrWhiteSpace(req.OperatorName))
                        existing.OperatorName = req.OperatorName.Trim();
                    await _context.SaveChangesAsync();

                    SetDeviceTokenCookie(existing.DeviceToken);
                    return Ok(new { success = true, deviceToken = existing.DeviceToken, deviceName = existing.Name });
                }
            }

            // 2. Vinculación nueva con el código maestro de 8 caracteres
            string? expectedMaster = await GetMasterPairingTokenAsync();
            if (string.IsNullOrWhiteSpace(expectedMaster))
                return BadRequest(new { success = false, message = "Generá primero el código QR desde Ajustes Generales en la PC." });

            if (string.IsNullOrWhiteSpace(req.Token) ||
                !string.Equals(req.Token.Trim(), expectedMaster, StringComparison.OrdinalIgnoreCase))
            {
                return Unauthorized(new { success = false, message = "Código de vinculación inválido." });
            }

            var dev = await CreateDeviceAsync(req.OperatorName, req.DeviceName);
            SetDeviceTokenCookie(dev.DeviceToken);
            return Ok(new { success = true, deviceToken = dev.DeviceToken, deviceName = dev.Name, message = "Dispositivo vinculado correctamente." });
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Me()
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok)
                return Unauthorized(new { blocked, message = blocked ? "Dispositivo bloqueado por el administrador." : "No vinculado." });

            return Ok(new
            {
                deviceId = dev?.Id,
                deviceName = dev?.Name ?? (User?.Identity?.Name ?? "Sesión Web"),
                operatorName = dev?.OperatorName ?? (User?.Identity?.Name ?? ""),
                branchId = dev?.BranchId,
                lockBranch = dev?.LockBranch ?? false,
                canAdjustStock = dev?.CanAdjustStock ?? true,
                canUpdatePrices = dev?.CanUpdatePrices ?? true,
                canPrintLabels = dev?.CanPrintLabels ?? true
            });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> UpdateOperator([FromBody] MobileOperatorRequest req)
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked });

            if (dev != null && req != null)
            {
                dev.OperatorName = string.IsNullOrWhiteSpace(req.OperatorName) ? null : req.OperatorName.Trim();
                await _context.SaveChangesAsync();
            }
            return Ok(new { success = true });
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetBranches()
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: false);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });

            var query = _context.Branches.AsNoTracking().Where(b => b.IsActive);
            if (dev != null && dev.LockBranch && dev.BranchId.HasValue)
                query = query.Where(b => b.Id == dev.BranchId.Value);

            var branches = await query
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Name)
                .Select(b => new { id = b.Id, code = b.Code, name = b.Name, isMain = b.IsMainBranch, badgeColor = b.BadgeColor })
                .ToListAsync();

            return Ok(branches);
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> SearchProducts(string q, int? branchId)
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });

            if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
                return Ok(Array.Empty<object>());

            string term = q.Trim();
            int activeBranchId = await ResolveBranchIdAsync(branchId, dev);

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

            return Ok(products.Select(p =>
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
            }));
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetProduct(string barcode, int? branchId)
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: false);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });

            if (string.IsNullOrWhiteSpace(barcode))
                return BadRequest(new { message = "Código vacío" });

            string clean = barcode.Trim();
            int activeBranchId = await ResolveBranchIdAsync(branchId, dev);

            if (dev != null)
            {
                dev.LastSeenAt = DateTime.Now;
                dev.LastIpAddress = GetClientIp();
                dev.ScansCount++;
                await _context.SaveChangesAsync();
            }

            Product? product = null;
            ProductPresentation? matchedPresentation = null;
            bool isScaleBarcode = false;

            int.TryParse(clean, out int parsedInternal);
            product = await _context.Products
                .AsNoTracking()
                .Include(p => p.VatRate)
                .FirstOrDefaultAsync(p => p.Barcode == clean || (parsedInternal > 0 && p.InternalCode == parsedInternal));

            if (product == null)
            {
                matchedPresentation = await _context.ProductPresentations
                    .AsNoTracking()
                    .Include(pr => pr.Product)
                        .ThenInclude(p => p!.VatRate)
                    .FirstOrDefaultAsync(pr => pr.Barcode == clean);
                product = matchedPresentation?.Product;
            }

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
            decimal effectivePrice = currentBp?.Price ?? product.Price;

            decimal? presentationPrice = null;
            if (matchedPresentation != null)
            {
                var bpp = await _context.BranchPresentationPrices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.BranchId == activeBranchId && x.ProductPresentationId == matchedPresentation.Id);
                presentationPrice = bpp?.Price ?? matchedPresentation.Price ?? (effectivePrice * matchedPresentation.Quantity);
            }

            return Ok(new
            {
                id = product.Id,
                name = product.Name,
                barcode = product.Barcode,
                internalCode = product.InternalCode,
                isPesable = product.IsPesable,
                vatRate = product.VatRate?.Rate ?? 0m,
                stock = currentBp?.Stock ?? 0m,
                minimumStock = currentBp?.MinimumStock ?? product.MinimumStock,
                price = effectivePrice,
                baseCost = currentBp?.BaseCost ?? 0m,
                profitMargin = currentBp?.ProfitMargin ?? 0m,
                needsLabelPrint = currentBp?.NeedsLabelPrint ?? product.NeedsLabelPrint,
                branchId = activeBranchId,
                isScaleBarcode,
                presentation = matchedPresentation == null ? null : new
                {
                    id = matchedPresentation.Id,
                    name = matchedPresentation.Name,
                    quantity = matchedPresentation.Quantity,
                    price = presentationPrice
                },
                otherBranches = allBranchProducts
                    .Where(bp => bp.BranchId != activeBranchId)
                    .Select(bp => new { branchCode = bp.Branch!.Code, branchName = bp.Branch!.Name, stock = bp.Stock, price = bp.Price })
                    .ToList()
            });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> UpdateStock(int id, int? branchId, decimal quantityChange, string? concept, string? operatorName)
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });
            if (dev != null && !dev.CanAdjustStock)
                return StatusCode(403, new { message = "Este celular no tiene permiso para modificar stock." });

            if (quantityChange == 0m) return BadRequest(new { message = "La variación debe ser distinta de 0." });

            int activeBranchId = await ResolveBranchIdAsync(branchId, dev);
            string opLabel = !string.IsNullOrWhiteSpace(operatorName) ? operatorName.Trim() : (dev?.OperatorName ?? dev?.Name ?? User?.Identity?.Name ?? "Móvil");
            string finalConcept = string.IsNullOrWhiteSpace(concept) ? $"Ajuste Móvil ({opLabel})" : $"{concept.Trim()} ({opLabel})";

            var movement = await _stockService.AdjustStockAsync(
                activeBranchId,
                id,
                quantityChange,
                quantityChange >= 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                finalConcept,
                saveChanges: true);

            if (movement == null) return NotFound(new { message = "Producto no encontrado" });

            var prodName = await _context.Products.AsNoTracking().Where(p => p.Id == id).Select(p => p.Name).FirstOrDefaultAsync();
            await _auditService.LogAsync(
                "Escáner Móvil",
                "AjusteStock",
                $"{prodName}: {(quantityChange >= 0 ? "+" : "")}{quantityChange:0.##} (Nuevo: {movement.NewStock:0.##}) · {dev?.Name ?? "Web"} ({opLabel})",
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
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });
            if (dev != null && !dev.CanAdjustStock)
                return StatusCode(403, new { message = "Este celular no tiene permiso para modificar stock." });

            int activeBranchId = await ResolveBranchIdAsync(branchId, dev);
            var bp = await _stockService.GetOrCreateBranchProductAsync(activeBranchId, id);
            decimal delta = Math.Round(exactStock - bp.Stock, 3);

            if (Math.Abs(delta) < 0.0001m)
                return Ok(new { newStock = bp.Stock, message = "El stock ya coincide con la cantidad ingresada." });

            string opLabel = !string.IsNullOrWhiteSpace(operatorName) ? operatorName.Trim() : (dev?.OperatorName ?? dev?.Name ?? User?.Identity?.Name ?? "Móvil");
            string finalConcept = string.IsNullOrWhiteSpace(concept) ? $"Conteo Físico Móvil ({opLabel})" : $"{concept.Trim()} ({opLabel})";

            var movement = await _stockService.AdjustStockAsync(
                activeBranchId,
                id,
                delta,
                delta >= 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                finalConcept,
                saveChanges: true);

            if (movement == null) return NotFound(new { message = "Producto no encontrado" });

            var prodName = await _context.Products.AsNoTracking().Where(p => p.Id == id).Select(p => p.Name).FirstOrDefaultAsync();
            await _auditService.LogAsync(
                "Escáner Móvil",
                "FijarStock",
                $"{prodName}: fijado en {exactStock:0.##} (dif. {(delta >= 0 ? "+" : "")}{delta:0.##}) · {dev?.Name ?? "Web"} ({opLabel})",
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
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });
            if (dev != null && !dev.CanUpdatePrices)
                return StatusCode(403, new { message = "Este celular no tiene permiso para cambiar precios." });

            if (newPrice <= 0m) return BadRequest(new { message = "El precio debe ser mayor a $0." });

            var product = await _context.Products.Include(p => p.VatRate).FirstOrDefaultAsync(p => p.Id == id);
            if (product == null) return NotFound(new { message = "Producto no encontrado" });

            int activeBranchId = await ResolveBranchIdAsync(branchId, dev);
            if (dev != null && dev.LockBranch) allBranches = false;

            var targetBranches = allBranches
                ? await _context.Branches.Where(b => b.IsActive).ToListAsync()
                : await _context.Branches.Where(b => b.Id == activeBranchId).ToListAsync();

            newPrice = Math.Round(newPrice, 2);
            decimal vatMult = 1m + ((product.VatRate?.Rate ?? 0m) / 100m);
            string opLabel = !string.IsNullOrWhiteSpace(operatorName) ? operatorName.Trim() : (dev?.OperatorName ?? dev?.Name ?? User?.Identity?.Name ?? "Móvil");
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
                $"{product.Name}: ${newPrice:N2} ({(allBranches ? "Todas" : $"Suc #{activeBranchId}")}) · {dev?.Name ?? "Web"} ({opLabel})",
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
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });
            if (dev != null && !dev.CanPrintLabels)
                return StatusCode(403, new { message = "Este celular no tiene permiso para enviar etiquetas." });

            var product = await _context.Products.FindAsync(id);
            if (product == null) return NotFound(new { message = "Producto no encontrado" });

            int activeBranchId = await ResolveBranchIdAsync(branchId, dev);
            var branch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == activeBranchId);
            var bp = await _stockService.GetOrCreateBranchProductAsync(activeBranchId, id);

            bp.NeedsLabelPrint = true;
            bp.LastModified = DateTime.Now;
            if (branch?.IsMainBranch == true) product.NeedsLabelPrint = true;

            await _context.SaveChangesAsync();
            return Ok(new { message = $"\"{product.Name}\" agregado a la cola de impresión ({branch?.Code ?? "Suc"})." });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> ApplyInventoryBatch([FromBody] MobileInventoryBatchRequest req)
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });
            if (dev != null && !dev.CanAdjustStock)
                return StatusCode(403, new { message = "Este celular no tiene permiso para aplicar inventarios." });

            if (req == null || req.Items == null || !req.Items.Any())
                return BadRequest(new { message = "No hay artículos en el conteo." });

            int activeBranchId = await ResolveBranchIdAsync(req.BranchId, dev);
            string opLabel = !string.IsNullOrWhiteSpace(req.OperatorName) ? req.OperatorName.Trim() : (dev?.OperatorName ?? dev?.Name ?? User?.Identity?.Name ?? "Móvil");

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
                    $"Inventario físico aplicado por {dev?.Name ?? "Web"} ({opLabel}): {adjusted} diferencia(s) de {req.Items.Count} contados.",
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

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> LookupBarcode(string barcode)
        {
            var (ok, blocked, _) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });

            string clean = (barcode ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clean))
                return BadRequest(new { found = false, message = "Código vacío." });

            var existingProd = await _context.Products.AsNoTracking()
                .Where(p => p.Barcode == clean || p.InternalCode.ToString() == clean)
                .Select(p => new { p.Name, p.InternalCode })
                .FirstOrDefaultAsync();
            if (existingProd != null)
                return Ok(new { existsLocally = true, found = false, message = $"El código ya pertenece a \"{existingProd.Name}\" (#{existingProd.InternalCode:D5})." });

            var existingPres = await _context.ProductPresentations.AsNoTracking()
                .Include(pr => pr.Product)
                .Where(pr => pr.Barcode == clean)
                .Select(pr => new { pr.Name, ProductName = pr.Product != null ? pr.Product.Name : pr.Name })
                .FirstOrDefaultAsync();
            if (existingPres != null)
                return Ok(new { existsLocally = true, found = false, message = $"El código ya pertenece a la presentación \"{existingPres.Name}\" de \"{existingPres.ProductName}\"." });

            var ext = await _barcodeLookup.LookupExternalAsync(clean);
            return Ok(new
            {
                existsLocally = false,
                found = ext.Found,
                barcode = ext.Barcode,
                name = ext.Name,
                brand = ext.Brand,
                quantity = ext.Quantity,
                categoryHint = ext.CategoryHint,
                imageUrl = ext.ImageUrl,
                source = ext.Source
            });
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetCatalogMetadata()
        {
            var (ok, blocked, _) = await ResolveAuthorizedDeviceAsync(touchLastSeen: false);
            if (!ok) return Unauthorized(new { blocked });

            var subCategories = await _context.SubCategories
                .AsNoTracking()
                .Include(sc => sc.Category)
                .OrderBy(sc => sc.Category!.Name)
                .ThenBy(sc => sc.Name)
                .Select(sc => new
                {
                    id = sc.Id,
                    label = (sc.Category != null ? sc.Category.Name + " · " : "") + sc.Name
                })
                .ToListAsync();

            var vatRates = await _context.VatRates
                .AsNoTracking()
                .Where(v => v.IsActive)
                .OrderByDescending(v => v.Rate)
                .Select(v => new { id = v.Id, name = v.Name, rate = v.Rate })
                .ToListAsync();

            return Ok(new { subCategories, vatRates });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> QuickCreateProduct([FromBody] MobileQuickCreateProductRequest req)
        {
            var (ok, blocked, dev) = await ResolveAuthorizedDeviceAsync(touchLastSeen: true);
            if (!ok) return Unauthorized(new { blocked, message = "Sesión móvil no autorizada." });
            if (dev != null && !dev.CanAdjustStock && !dev.CanUpdatePrices)
                return StatusCode(403, new { message = "Este celular no tiene permiso para dar de alta productos." });

            if (req == null || string.IsNullOrWhiteSpace(req.Name))
                return BadRequest(new { message = "El nombre del producto es obligatorio." });
            if (req.Price <= 0m)
                return BadRequest(new { message = "El precio de venta debe ser mayor a $0." });

            string? cleanBarcode = string.IsNullOrWhiteSpace(req.Barcode) ? null : req.Barcode.Trim();
            if (!string.IsNullOrWhiteSpace(cleanBarcode))
            {
                var dupProd = await _context.Products.AsNoTracking()
                    .Where(p => p.Barcode == cleanBarcode || p.InternalCode.ToString() == cleanBarcode)
                    .Select(p => new { p.Name, p.InternalCode })
                    .FirstOrDefaultAsync();
                if (dupProd != null)
                    return BadRequest(new { message = $"El código de barras {cleanBarcode} ya pertenece a \"{dupProd.Name}\" (#{dupProd.InternalCode:D5})." });

                var dupPres = await _context.ProductPresentations.AsNoTracking()
                    .Include(pr => pr.Product)
                    .Where(pr => pr.Barcode == cleanBarcode)
                    .Select(pr => new { pr.Name, ProductName = pr.Product != null ? pr.Product.Name : pr.Name })
                    .FirstOrDefaultAsync();
                if (dupPres != null)
                    return BadRequest(new { message = $"El código de barras {cleanBarcode} ya pertenece a la presentación \"{dupPres.Name}\" de \"{dupPres.ProductName}\"." });
            }

            int activeBranchId = await ResolveBranchIdAsync(req.BranchId, dev);
            int? subCatId = req.SubCategoryId > 0 ? req.SubCategoryId : null;
            if (!subCatId.HasValue)
            {
                subCatId = await _context.SubCategories.AsNoTracking().Select(s => (int?)s.Id).FirstOrDefaultAsync();
            }

            int? vatRateId = req.VatRateId > 0 ? req.VatRateId : null;
            decimal vatRatePct = 21m;
            if (!vatRateId.HasValue)
            {
                var defVat = await _context.VatRates.AsNoTracking().Where(v => v.IsActive).OrderByDescending(v => v.Rate == 21m).ThenByDescending(v => v.Rate).FirstOrDefaultAsync();
                vatRateId = defVat?.Id;
                vatRatePct = defVat?.Rate ?? 21m;
            }
            else
            {
                vatRatePct = await _context.VatRates.AsNoTracking().Where(v => v.Id == vatRateId.Value).Select(v => v.Rate).FirstOrDefaultAsync();
            }

            int maxCode = await _context.Products.AnyAsync() ? await _context.Products.MaxAsync(p => p.InternalCode) : 0;
            int nextCode = maxCode + 1;

            decimal cost = Math.Max(0m, Math.Round(req.BaseCost, 2));
            decimal price = Math.Round(req.Price, 2);
            decimal margin = 0m;
            if (cost > 0m)
            {
                decimal baseWithVat = cost * (1m + vatRatePct / 100m);
                if (baseWithVat > 0m) margin = Math.Round(((price / baseWithVat) - 1m) * 100m, 2);
            }

            string? savedImg = null;
            if (!string.IsNullOrWhiteSpace(req.ExternalImageUrl))
            {
                savedImg = await _barcodeLookup.DownloadProductImageAsync(req.ExternalImageUrl, _env.WebRootPath, nextCode);
            }

            var product = new Product
            {
                InternalCode = nextCode,
                Barcode = cleanBarcode,
                Name = req.Name.Trim(),
                SubCategoryId = subCatId,
                VatRateId = vatRateId,
                Price = price,
                Stock = req.InitialStock,
                MinimumStock = Math.Max(0m, req.MinimumStock),
                ImageUrl = savedImg,
                IsActive = true,
                CreationDate = DateTime.Now,
                NeedsLabelPrint = true
            };

            try
            {
                _context.Products.Add(product);
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return BadRequest(new { message = $"No se pudo crear: el código de barras {cleanBarcode} ya está registrado en otro artículo." });
            }

            await _stockService.EnsureProductInAllBranchesAsync(
                product.Id,
                initialPrice: price,
                initialStock: req.InitialStock,
                initialStockBranchId: activeBranchId,
                minimumStock: product.MinimumStock,
                baseCost: cost,
                profitMargin: margin,
                internalTax: 0m);

            var bp = await _stockService.GetOrCreateBranchProductAsync(activeBranchId, product.Id);
            bp.NeedsLabelPrint = true;

            if (req.InitialStock != 0m)
            {
                _context.StockMovements.Add(new StockMovement
                {
                    Date = DateTime.Now,
                    ProductId = product.Id,
                    BranchId = activeBranchId,
                    Quantity = req.InitialStock,
                    Type = req.InitialStock > 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                    Concept = $"Alta Rápida Móvil ({dev?.OperatorName ?? dev?.Name ?? "Móvil"})",
                    PreviousStock = 0,
                    NewStock = req.InitialStock
                });
            }

            _context.ProductPrices.Add(new ProductPrice
            {
                ProductId = product.Id,
                BranchId = activeBranchId,
                BaseCost = cost,
                ProfitMargin = margin,
                InternalTax = 0m,
                FinalPrice = price,
                UpdateDate = DateTime.Now
            });

            await _context.SaveChangesAsync();

            string opLabel = !string.IsNullOrWhiteSpace(req.OperatorName) ? req.OperatorName.Trim() : (dev?.OperatorName ?? dev?.Name ?? "Móvil");
            await _auditService.LogAsync(
                "Escáner Móvil",
                "AltaProducto",
                $"Alta rápida: {product.Name} (Cód: {cleanBarcode ?? "-"}, Precio: ${price:N2}, Stock: {req.InitialStock:0.##}) por {opLabel}",
                entityName: "Product",
                entityId: product.Id.ToString(),
                severity: "Info",
                branchId: activeBranchId);

            return Ok(new
            {
                success = true,
                id = product.Id,
                barcode = product.Barcode ?? product.InternalCode.ToString("D5"),
                name = product.Name,
                message = $"Producto \"{product.Name}\" creado y listo para vender."
            });
        }

        // ==================== PANEL ADMIN DE DISPOSITIVOS CONECTADOS ====================

        [Authorize(Policy = Permissions.Config.View)]
        public async Task<IActionResult> Devices()
        {
            var devices = await _context.MobileDevices
                .AsNoTracking()
                .Include(d => d.Branch)
                .OrderByDescending(d => d.LastSeenAt)
                .ToListAsync();

            ViewBag.Branches = await _context.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Name).ToListAsync();
            return View(devices);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Manage)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateDevice(
            int id,
            string name,
            string? operatorName,
            int? branchId,
            bool lockBranch,
            bool canAdjustStock,
            bool canUpdatePrices,
            bool canPrintLabels,
            bool isBlocked)
        {
            var dev = await _context.MobileDevices.FindAsync(id);
            if (dev == null) return NotFound();

            dev.Name = string.IsNullOrWhiteSpace(name) ? dev.Name : name.Trim();
            dev.OperatorName = string.IsNullOrWhiteSpace(operatorName) ? null : operatorName.Trim();
            dev.BranchId = branchId > 0 ? branchId : null;
            dev.LockBranch = lockBranch && dev.BranchId.HasValue;
            dev.CanAdjustStock = canAdjustStock;
            dev.CanUpdatePrices = canUpdatePrices;
            dev.CanPrintLabels = canPrintLabels;
            dev.IsBlocked = isBlocked;

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Escáner Móvil",
                "ConfigurarDispositivo",
                $"Dispositivo actualizado: {dev.Name} (Stock:{canAdjustStock}, Precios:{canUpdatePrices}, Etiquetas:{canPrintLabels}, Bloqueado:{isBlocked})",
                entityName: "MobileDevice",
                entityId: dev.Id.ToString(),
                severity: "Info");

            TempData["Success"] = $"Dispositivo \"{dev.Name}\" actualizado correctamente.";
            return RedirectToAction(nameof(Devices));
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Manage)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleBlock(int id)
        {
            var dev = await _context.MobileDevices.FindAsync(id);
            if (dev == null) return NotFound();

            dev.IsBlocked = !dev.IsBlocked;
            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Escáner Móvil",
                dev.IsBlocked ? "BloquearDispositivo" : "DesbloquearDispositivo",
                $"Dispositivo \"{dev.Name}\" {(dev.IsBlocked ? "bloqueado" : "desbloqueado")}.",
                entityName: "MobileDevice",
                entityId: dev.Id.ToString(),
                severity: "Warning");

            TempData["Success"] = dev.IsBlocked
                ? $"Dispositivo \"{dev.Name}\" bloqueado."
                : $"Dispositivo \"{dev.Name}\" reactivado.";
            return RedirectToAction(nameof(Devices));
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Manage)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RevokeDevice(int id)
        {
            var dev = await _context.MobileDevices.FindAsync(id);
            if (dev == null) return NotFound();

            string name = dev.Name;
            _context.MobileDevices.Remove(dev);
            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Escáner Móvil",
                "DesvincularDispositivo",
                $"Dispositivo \"{name}\" desvinculado permanentemente.",
                entityName: "MobileDevice",
                entityId: id.ToString(),
                severity: "Warning");

            TempData["Success"] = $"Dispositivo \"{name}\" desvinculado. Deberá escanear el QR nuevamente para conectarse.";
            return RedirectToAction(nameof(Devices));
        }
    }

    public class MobilePairRequest
    {
        public string? Token { get; set; }
        public string? DeviceToken { get; set; }
        public string? OperatorName { get; set; }
        public string? DeviceName { get; set; }
    }

    public class MobileOperatorRequest
    {
        public string? OperatorName { get; set; }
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

    public class MobileQuickCreateProductRequest
    {
        public string? Barcode { get; set; }
        public string Name { get; set; } = string.Empty;
        public int? SubCategoryId { get; set; }
        public int? VatRateId { get; set; }
        public decimal BaseCost { get; set; }
        public decimal Price { get; set; }
        public decimal InitialStock { get; set; }
        public decimal MinimumStock { get; set; }
        public string? ExternalImageUrl { get; set; }
        public int? BranchId { get; set; }
        public string? OperatorName { get; set; }
    }
}
