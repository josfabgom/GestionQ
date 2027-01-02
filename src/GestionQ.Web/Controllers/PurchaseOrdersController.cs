using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Purchases.View)]
    public class PurchaseOrdersController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IBranchContextService _branchContext;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IEmailService _emailService;
        private readonly IAuditService _auditService;
        private readonly IConfiguration _config;

        public PurchaseOrdersController(
            ApplicationDbContext context,
            IBranchContextService branchContext,
            UserManager<IdentityUser> userManager,
            IEmailService emailService,
            IAuditService auditService,
            IConfiguration config)
        {
            _context = context;
            _branchContext = branchContext;
            _userManager = userManager;
            _emailService = emailService;
            _auditService = auditService;
            _config = config;
        }

        private async Task<string> GenerateNextOrderNumberAsync()
        {
            var last = await _context.PurchaseOrders
                .AsNoTracking()
                .OrderByDescending(o => o.Id)
                .Select(o => new { o.Id, o.OrderNumber })
                .FirstOrDefaultAsync();

            int next = (last?.Id ?? 0) + 1;
            if (last != null && last.OrderNumber.StartsWith("OC-") && int.TryParse(last.OrderNumber.Substring(3), out int parsed) && parsed >= next)
                next = parsed + 1;

            return $"OC-{next:D6}";
        }

        public async Task<IActionResult> Index(string? status)
        {
            var branchId = await _branchContext.GetCurrentBranchIdAsync();
            var query = _context.PurchaseOrders
                .AsNoTracking()
                .Include(o => o.Supplier)
                .Include(o => o.Branch)
                .Include(o => o.Items)
                .Include(o => o.ConvertedPurchase)
                .AsQueryable();

            if (branchId.HasValue)
                query = query.Where(o => o.BranchId == branchId.Value);

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PurchaseOrderStatus>(status, true, out var st))
                query = query.Where(o => o.Status == st);

            var orders = await query
                .OrderByDescending(o => o.OrderDate)
                .ThenByDescending(o => o.Id)
                .ToListAsync();

            ViewBag.StatusFilter = status ?? "";
            return View(orders);
        }

        [Authorize(Policy = Permissions.Purchases.Create)]
        public async Task<IActionResult> Create(int? supplierId)
        {
            ViewBag.Suppliers = await _context.Suppliers.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
            ViewBag.Branches = await _branchContext.GetAccessibleBranchesAsync();
            ViewBag.DefaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            ViewBag.PreselectedSupplierId = supplierId;
            return View();
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(int supplierId, int branchId, DateTime orderDate, DateTime? expectedDate, string? notes, string itemsJson)
        {
            var dtoItems = JsonSerializer.Deserialize<List<PurchaseOrderItemInput>>(
                string.IsNullOrWhiteSpace(itemsJson) ? "[]" : itemsJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

            dtoItems = dtoItems.Where(i => i.ProductId > 0 && i.Quantity > 0).ToList();
            if (supplierId <= 0 || !dtoItems.Any())
            {
                TempData["Error"] = "Debe seleccionar un proveedor y al menos un artículo.";
                return RedirectToAction(nameof(Create), new { supplierId });
            }

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = branchId > 0 ? branchId : await _branchContext.GetEffectiveWriteBranchIdAsync();

            var order = new PurchaseOrder
            {
                OrderNumber = await GenerateNextOrderNumberAsync(),
                SupplierId = supplierId,
                BranchId = targetBranchId,
                OrderDate = orderDate.Date,
                ExpectedDate = expectedDate?.Date,
                Notes = notes?.Trim(),
                Status = PurchaseOrderStatus.Draft,
                CreatedByUserId = user?.Id,
                CreatedAt = DateTime.Now
            };

            decimal total = 0m;
            foreach (var dto in dtoItems)
            {
                var item = new PurchaseOrderItem
                {
                    ProductId = dto.ProductId,
                    Description = dto.Description?.Trim(),
                    Quantity = dto.Quantity,
                    EstimatedUnitCost = Math.Round(dto.EstimatedUnitCost, 2)
                };
                total += item.SubTotal;
                order.Items.Add(item);
            }
            order.TotalEstimated = Math.Round(total, 2);

            _context.PurchaseOrders.Add(order);
            await _context.SaveChangesAsync();

            TempData["Success"] = $"Orden de Compra {order.OrderNumber} creada correctamente.";
            return RedirectToAction(nameof(Details), new { id = order.Id });
        }

        [Authorize(Policy = Permissions.Purchases.Create)]
        public async Task<IActionResult> GenerateFromLowStock()
        {
            int branchId = await _branchContext.GetEffectiveWriteBranchIdAsync();

            var lowStockBps = await _context.BranchProducts
                .AsNoTracking()
                .Include(bp => bp.Product)
                .Where(bp => bp.BranchId == branchId &&
                             bp.Product != null &&
                             bp.Product.IsActive &&
                             !bp.Product.IsDepartment &&
                             bp.MinimumStock > 0 &&
                             bp.Stock <= bp.MinimumStock)
                .OrderBy(bp => bp.Stock - bp.MinimumStock)
                .Take(120)
                .ToListAsync();

            var prodIds = lowStockBps.Select(bp => bp.ProductId).ToList();

            // Resolver proveedor habitual por SupplierProductMapping o por última compra recibida
            var mappings = await _context.SupplierProductMappings
                .AsNoTracking()
                .Where(m => prodIds.Contains(m.ProductId))
                .OrderByDescending(m => m.LastUsedAt)
                .ToListAsync();
            var mapByProd = mappings.GroupBy(m => m.ProductId).ToDictionary(g => g.Key, g => g.First().SupplierId);

            var lastPurchases = await _context.PurchaseItems
                .AsNoTracking()
                .Include(pi => pi.Purchase)
                .Where(pi => prodIds.Contains(pi.ProductId) && pi.Purchase != null && pi.Purchase.Status == PurchaseStatus.Received)
                .OrderByDescending(pi => pi.Purchase!.InvoiceDate)
                .Select(pi => new { pi.ProductId, pi.Purchase!.SupplierId, pi.UnitCost })
                .ToListAsync();
            var lastPurchMap = lastPurchases.GroupBy(x => x.ProductId).ToDictionary(g => g.Key, g => g.First());

            var suppliers = await _context.Suppliers.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
            int? fallbackSupplierId = suppliers.FirstOrDefault()?.Id;

            var rows = new List<LowStockReplenishRow>();
            foreach (var bp in lowStockBps)
            {
                int? supId = null;
                decimal estCost = bp.BaseCost;
                if (mapByProd.TryGetValue(bp.ProductId, out int mappedSup))
                    supId = mappedSup;
                if (lastPurchMap.TryGetValue(bp.ProductId, out var lp))
                {
                    supId ??= lp.SupplierId;
                    if (estCost <= 0 && lp.UnitCost > 0) estCost = lp.UnitCost;
                }
                supId ??= fallbackSupplierId;

                decimal suggestedQty = Math.Max(1m, Math.Ceiling((bp.MinimumStock * 2m) - Math.Max(0m, bp.Stock)));
                rows.Add(new LowStockReplenishRow
                {
                    ProductId = bp.ProductId,
                    ProductName = bp.Product!.Name,
                    Barcode = bp.Product.Barcode ?? bp.Product.InternalCode.ToString("D5"),
                    CurrentStock = bp.Stock,
                    MinimumStock = bp.MinimumStock,
                    SuggestedQty = suggestedQty,
                    EstimatedUnitCost = Math.Round(estCost, 2),
                    SupplierId = supId ?? 0,
                    Selected = supId.HasValue
                });
            }

            ViewBag.Suppliers = suppliers;
            ViewBag.BranchId = branchId;
            return View(rows);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateFromLowStock(int branchId, List<LowStockReplenishRow> rows)
        {
            var chosen = rows.Where(r => r.Selected && r.SupplierId > 0 && r.SuggestedQty > 0).ToList();
            if (!chosen.Any())
            {
                TempData["Error"] = "No seleccionaste ningún artículo con proveedor asignado.";
                return RedirectToAction(nameof(GenerateFromLowStock));
            }

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = branchId > 0 ? branchId : await _branchContext.GetEffectiveWriteBranchIdAsync();

            var grouped = chosen.GroupBy(r => r.SupplierId).ToList();
            var createdNumbers = new List<string>();

            foreach (var grp in grouped)
            {
                string num = await GenerateNextOrderNumberAsync();
                var po = new PurchaseOrder
                {
                    OrderNumber = num,
                    SupplierId = grp.Key,
                    BranchId = targetBranchId,
                    OrderDate = DateTime.Today,
                    ExpectedDate = DateTime.Today.AddDays(5),
                    Status = PurchaseOrderStatus.Draft,
                    Notes = "Generada automáticamente desde Alerta de Stock Bajo.",
                    CreatedByUserId = user?.Id,
                    CreatedAt = DateTime.Now
                };

                decimal total = 0m;
                foreach (var item in grp)
                {
                    var line = new PurchaseOrderItem
                    {
                        ProductId = item.ProductId,
                        Description = item.ProductName,
                        Quantity = item.SuggestedQty,
                        EstimatedUnitCost = Math.Round(item.EstimatedUnitCost, 2)
                    };
                    total += line.SubTotal;
                    po.Items.Add(line);
                }
                po.TotalEstimated = Math.Round(total, 2);

                _context.PurchaseOrders.Add(po);
                await _context.SaveChangesAsync();
                createdNumbers.Add(num);
            }

            await _auditService.LogAsync(
                "Compras",
                "GenerarOCStockBajo",
                $"Se generaron {createdNumbers.Count} orden(es) de compra desde Stock Bajo: {string.Join(", ", createdNumbers)}",
                severity: "Info",
                branchId: targetBranchId);

            TempData["Success"] = $"Se crearon {createdNumbers.Count} Orden(es) de Compra: {string.Join(", ", createdNumbers)}.";
            return RedirectToAction(nameof(Index));
        }

        public async Task<IActionResult> Details(int id)
        {
            var order = await _context.PurchaseOrders
                .AsNoTracking()
                .Include(o => o.Supplier)
                .Include(o => o.Branch)
                .Include(o => o.CreatedByUser)
                .Include(o => o.ConvertedPurchase)
                .Include(o => o.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(o => o.Id == id);

            if (order == null) return NotFound();
            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            return View(order);
        }

        public async Task<IActionResult> Print(int id)
        {
            var order = await _context.PurchaseOrders
                .AsNoTracking()
                .Include(o => o.Supplier)
                .Include(o => o.Branch)
                .Include(o => o.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(o => o.Id == id);

            if (order == null) return NotFound();

            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            ViewBag.CompanyCuit = _config["CompanyInfo:Cuit"] ?? "";
            ViewBag.CompanyAddress = _config["CompanyInfo:Address"] ?? "";
            ViewBag.CompanyPhone = _config["CompanyInfo:Phone"] ?? "";
            return View(order);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAsSent(int id)
        {
            var order = await _context.PurchaseOrders.FindAsync(id);
            if (order == null) return NotFound();
            if (order.Status == PurchaseOrderStatus.Draft)
            {
                order.Status = PurchaseOrderStatus.Sent;
                order.SentAt = DateTime.Now;
                await _context.SaveChangesAsync();
                TempData["Success"] = $"Orden {order.OrderNumber} marcada como Enviada al proveedor.";
            }
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendEmail(int id, string? targetEmail)
        {
            var order = await _context.PurchaseOrders
                .Include(o => o.Supplier)
                .Include(o => o.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(o => o.Id == id);

            if (order == null) return NotFound();
            string email = !string.IsNullOrWhiteSpace(targetEmail) ? targetEmail.Trim() : (order.Supplier?.Email ?? "");
            if (string.IsNullOrWhiteSpace(email))
            {
                TempData["Error"] = "El proveedor no tiene un email configurado.";
                return RedirectToAction(nameof(Details), new { id });
            }

            try
            {
                string company = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
                string rowsHtml = string.Join("", order.Items.Select(i =>
                    $"<tr><td style='padding:6px;border-bottom:1px solid #ddd;'>{i.Product?.Name ?? i.Description}</td>" +
                    $"<td style='padding:6px;border-bottom:1px solid #ddd;text-align:right;'>{i.Quantity:0.##}</td>" +
                    $"<td style='padding:6px;border-bottom:1px solid #ddd;text-align:right;'>${i.EstimatedUnitCost:N2}</td></tr>"));

                string html = $"<h2>Orden de Compra {order.OrderNumber} - {company}</h2>" +
                              $"<p>Estimado/a {order.Supplier?.Name}, adjuntamos el detalle de nuestro pedido:</p>" +
                              $"<table style='width:100%;border-collapse:collapse;'><thead><tr><th style='text-align:left;'>Artículo</th><th style='text-align:right;'>Cantidad</th><th style='text-align:right;'>Costo Est.</th></tr></thead><tbody>{rowsHtml}</tbody></table>" +
                              $"<p><strong>Total Estimado: ${order.TotalEstimated:N2}</strong></p>" +
                              (!string.IsNullOrWhiteSpace(order.Notes) ? $"<p>Notas: {order.Notes}</p>" : "");

                await _emailService.SendEmailAsync(email, $"Orden de Compra {order.OrderNumber} - {company}", html);

                if (order.Status == PurchaseOrderStatus.Draft)
                {
                    order.Status = PurchaseOrderStatus.Sent;
                    order.SentAt = DateTime.Now;
                    await _context.SaveChangesAsync();
                }

                TempData["Success"] = $"Orden {order.OrderNumber} enviada por email a {email}.";
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Error al enviar email: " + ex.Message;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Purchases.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id)
        {
            var order = await _context.PurchaseOrders.FindAsync(id);
            if (order == null) return NotFound();
            order.Status = PurchaseOrderStatus.Cancelled;
            await _context.SaveChangesAsync();
            TempData["Success"] = $"Orden {order.OrderNumber} anulada.";
            return RedirectToAction(nameof(Index));
        }
    }

    public class PurchaseOrderItemInput
    {
        public int ProductId { get; set; }
        public string? Description { get; set; }
        public decimal Quantity { get; set; }
        public decimal EstimatedUnitCost { get; set; }
    }

    public class LowStockReplenishRow
    {
        public bool Selected { get; set; }
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string Barcode { get; set; } = string.Empty;
        public decimal CurrentStock { get; set; }
        public decimal MinimumStock { get; set; }
        public decimal SuggestedQty { get; set; }
        public decimal EstimatedUnitCost { get; set; }
        public int SupplierId { get; set; }
    }
}
