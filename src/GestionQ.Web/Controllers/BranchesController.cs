using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize]
    public class BranchesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IBranchContextService _branchContext;
        private readonly UserManager<IdentityUser> _userManager;

        public BranchesController(
            ApplicationDbContext context,
            IBranchContextService branchContext,
            UserManager<IdentityUser> userManager)
        {
            _context = context;
            _branchContext = branchContext;
            _userManager = userManager;
        }

        [HttpPost]
        public async Task<IActionResult> SetContext(string? branchId, string? returnUrl)
        {
            if (string.IsNullOrEmpty(branchId) || branchId.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (await _branchContext.CanViewAllBranchesAsync())
                {
                    _branchContext.SetCurrentBranchCookie(null);
                }
            }
            else if (int.TryParse(branchId, out int parsedId))
            {
                if (await _branchContext.CanAccessBranchAsync(parsedId))
                {
                    _branchContext.SetCurrentBranchCookie(parsedId);
                }
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }
            return RedirectToAction("Index", "Home");
        }

        [Authorize(Policy = Permissions.Branches.View)]
        public async Task<IActionResult> Index()
        {
            var branches = await _context.Branches
                .Include(b => b.PointsOfSale)
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Name)
                .ToListAsync();

            var today = DateTime.Today;
            var salesTodayByBranch = await _context.Sales
                .Where(s => !s.IsCancelled && s.Date >= today && s.BranchId != null)
                .GroupBy(s => s.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Total = g.Sum(x => x.TotalAmount), Count = g.Count() })
                .ToDictionaryAsync(x => x.BranchId, x => (x.Total, x.Count));

            var openRegistersByBranch = await _context.CashRegisters
                .Where(c => c.ClosingDate == null && c.BranchId != null)
                .GroupBy(c => c.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.BranchId, x => x.Count);

            var stockStatsByBranch = await _context.BranchProducts
                .Where(bp => bp.Product != null && !bp.Product.IsDepartment)
                .GroupBy(bp => bp.BranchId)
                .Select(g => new
                {
                    BranchId = g.Key,
                    ProductsWithStock = g.Count(x => x.Stock > 0),
                    TotalUnits = g.Sum(x => x.Stock),
                    ValuedStock = g.Sum(x => x.Stock * x.Price)
                })
                .ToDictionaryAsync(x => x.BranchId, x => (x.ProductsWithStock, x.TotalUnits, x.ValuedStock));

            ViewBag.SalesTodayByBranch = salesTodayByBranch;
            ViewBag.OpenRegistersByBranch = openRegistersByBranch;
            ViewBag.StockStatsByBranch = stockStatsByBranch;

            return View(branches);
        }

        [Authorize(Policy = Permissions.Branches.Create)]
        public async Task<IActionResult> Create()
        {
            var existingBranches = await _context.Branches
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Name)
                .ToListAsync();

            int nextNum = existingBranches.Count + 1;
            string suggestedCode = $"SUC-{nextNum:D2}";
            while (existingBranches.Any(b => b.Code.Equals(suggestedCode, StringComparison.OrdinalIgnoreCase)))
            {
                nextNum++;
                suggestedCode = $"SUC-{nextNum:D2}";
            }

            ViewBag.ExistingBranches = existingBranches;
            var colors = new[] { "#3b82f6", "#10b981", "#f59e0b", "#ec4899", "#8b5cf6", "#06b6d4", "#ef4444", "#84cc16" };
            var model = new Branch
            {
                Code = suggestedCode,
                BadgeColor = colors[(nextNum - 1) % colors.Length],
                IsActive = true
            };
            return View(model);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Branches.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            Branch model,
            string priceInitMode = "copy",
            int? sourceBranchId = null,
            decimal priceAdjustmentPercent = 0m)
        {
            model.Code = (model.Code ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(model.Code))
            {
                ModelState.AddModelError(nameof(Branch.Code), "El código de sucursal es obligatorio.");
            }
            else if (await _context.Branches.AnyAsync(b => b.Code == model.Code))
            {
                ModelState.AddModelError(nameof(Branch.Code), $"Ya existe una sucursal con el código '{model.Code}'.");
            }

            if (!ModelState.IsValid)
            {
                ViewBag.ExistingBranches = await _context.Branches.OrderByDescending(b => b.IsMainBranch).ThenBy(b => b.Name).ToListAsync();
                return View(model);
            }

            model.CreatedAt = DateTime.Now;
            if (!await _context.Branches.AnyAsync())
            {
                model.IsMainBranch = true;
            }

            _context.Branches.Add(model);
            await _context.SaveChangesAsync();

            // Inicializar BranchProducts y BranchPresentationPrices para todo el catálogo maestro
            var products = await _context.Products.AsNoTracking().ToListAsync();
            var sourcePrices = new Dictionary<int, BranchProduct>();
            var sourcePresPrices = new Dictionary<int, BranchPresentationPrice>();

            if (priceInitMode == "copy")
            {
                int resolvedSourceId = sourceBranchId ??
                    (await _context.Branches.Where(b => b.IsMainBranch && b.Id != model.Id).Select(b => (int?)b.Id).FirstOrDefaultAsync()
                     ?? await _context.Branches.Where(b => b.Id != model.Id).Select(b => (int?)b.Id).FirstOrDefaultAsync()
                     ?? 0);

                if (resolvedSourceId > 0)
                {
                    sourcePrices = await _context.BranchProducts
                        .AsNoTracking()
                        .Where(bp => bp.BranchId == resolvedSourceId)
                        .ToDictionaryAsync(bp => bp.ProductId);

                    sourcePresPrices = await _context.BranchPresentationPrices
                        .AsNoTracking()
                        .Where(bpp => bpp.BranchId == resolvedSourceId)
                        .ToDictionaryAsync(bpp => bpp.ProductPresentationId);
                }
            }

            decimal multiplier = 1m + (priceAdjustmentPercent / 100m);
            var now = DateTime.Now;
            var branchProducts = new List<BranchProduct>(products.Count);

            foreach (var p in products)
            {
                decimal price = 0m;
                decimal baseCost = 0m;
                decimal margin = 0m;
                decimal tax = 0m;
                decimal minStock = p.MinimumStock;

                if (priceInitMode == "copy")
                {
                    if (sourcePrices.TryGetValue(p.Id, out var src))
                    {
                        baseCost = src.BaseCost;
                        margin = src.ProfitMargin;
                        tax = src.InternalTax;
                        price = Math.Round(src.Price * multiplier, 2);
                        minStock = src.MinimumStock;
                    }
                    else
                    {
                        price = Math.Round(p.Price * multiplier, 2);
                    }
                }

                branchProducts.Add(new BranchProduct
                {
                    BranchId = model.Id,
                    ProductId = p.Id,
                    Stock = 0m,
                    MinimumStock = minStock,
                    BaseCost = baseCost,
                    ProfitMargin = margin,
                    InternalTax = tax,
                    Price = price,
                    NeedsLabelPrint = price > 0,
                    IsActiveInBranch = p.IsActive,
                    LastModified = now
                });
            }

            _context.BranchProducts.AddRange(branchProducts);

            var presentations = await _context.ProductPresentations.AsNoTracking().ToListAsync();
            if (presentations.Count > 0)
            {
                var branchPresList = new List<BranchPresentationPrice>(presentations.Count);
                foreach (var pres in presentations)
                {
                    decimal? presPrice = null;
                    decimal? presMargin = pres.ProfitMargin;

                    if (priceInitMode == "copy")
                    {
                        if (sourcePresPrices.TryGetValue(pres.Id, out var srcPres) && srcPres.Price.HasValue)
                        {
                            presPrice = Math.Round(srcPres.Price.Value * multiplier, 2);
                            presMargin = srcPres.ProfitMargin;
                        }
                        else if (pres.Price.HasValue)
                        {
                            presPrice = Math.Round(pres.Price.Value * multiplier, 2);
                        }
                    }

                    branchPresList.Add(new BranchPresentationPrice
                    {
                        BranchId = model.Id,
                        ProductPresentationId = pres.Id,
                        Price = presPrice,
                        ProfitMargin = presMargin,
                        NeedsLabelPrint = presPrice.HasValue && presPrice.Value > 0,
                        LastModified = now
                    });
                }
                _context.BranchPresentationPrices.AddRange(branchPresList);
            }

            await _context.SaveChangesAsync();

            TempData["Message"] = $"Sucursal '{model.Name}' ({model.Code}) creada con {branchProducts.Count} productos inicializados.";
            return RedirectToAction(nameof(Details), new { id = model.Id });
        }

        [Authorize(Policy = Permissions.Branches.Edit)]
        public async Task<IActionResult> Edit(int id)
        {
            var branch = await _context.Branches.FindAsync(id);
            if (branch == null) return NotFound();
            return View(branch);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Branches.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(Branch model)
        {
            model.Code = (model.Code ?? string.Empty).Trim().ToUpperInvariant();
            var existing = await _context.Branches.FindAsync(model.Id);
            if (existing == null) return NotFound();

            if (await _context.Branches.AnyAsync(b => b.Code == model.Code && b.Id != model.Id))
            {
                ModelState.AddModelError(nameof(Branch.Code), $"Ya existe otra sucursal con el código '{model.Code}'.");
            }

            if (!model.IsActive && existing.IsMainBranch)
            {
                ModelState.AddModelError(nameof(Branch.IsActive), "No se puede desactivar la Casa Central.");
            }

            if (!ModelState.IsValid)
            {
                return View(model);
            }

            existing.Code = model.Code;
            existing.Name = model.Name;
            existing.FantasyName = model.FantasyName;
            existing.BadgeColor = string.IsNullOrWhiteSpace(model.BadgeColor) ? "#3b82f6" : model.BadgeColor;
            existing.Address = model.Address;
            existing.City = model.City;
            existing.Phone = model.Phone;
            existing.Email = model.Email;
            existing.IsWarehouseOnly = model.IsWarehouseOnly;
            existing.IsActive = model.IsActive;

            await _context.SaveChangesAsync();
            TempData["Message"] = $"Sucursal '{existing.Name}' actualizada correctamente.";
            return RedirectToAction(nameof(Details), new { id = existing.Id });
        }

        [Authorize(Policy = Permissions.Branches.View)]
        public async Task<IActionResult> Details(int id)
        {
            var branch = await _context.Branches
                .Include(b => b.PointsOfSale)
                .Include(b => b.UserBranches)
                    .ThenInclude(ub => ub.User)
                .FirstOrDefaultAsync(b => b.Id == id);

            if (branch == null) return NotFound();

            var today = DateTime.Today;
            ViewBag.SalesToday = await _context.Sales
                .Where(s => !s.IsCancelled && s.BranchId == id && s.Date >= today)
                .SumAsync(s => (decimal?)s.TotalAmount) ?? 0m;

            ViewBag.SalesTodayCount = await _context.Sales
                .CountAsync(s => !s.IsCancelled && s.BranchId == id && s.Date >= today);

            ViewBag.OpenRegistersCount = await _context.CashRegisters
                .CountAsync(c => c.BranchId == id && c.ClosingDate == null);

            ViewBag.StockUnits = await _context.BranchProducts
                .Where(bp => bp.BranchId == id && bp.Product != null && !bp.Product.IsDepartment)
                .SumAsync(bp => (decimal?)bp.Stock) ?? 0m;

            ViewBag.StockValued = await _context.BranchProducts
                .Where(bp => bp.BranchId == id && bp.Product != null && !bp.Product.IsDepartment)
                .SumAsync(bp => (decimal?)(bp.Stock * bp.Price)) ?? 0m;

            ViewBag.CentralCashBalance =
                (await _context.CentralCashMovements.Where(m => m.BranchId == id && m.Type == "Ingreso").SumAsync(m => (decimal?)m.Amount) ?? 0m)
                - (await _context.CentralCashMovements.Where(m => m.BranchId == id && m.Type == "Egreso").SumAsync(m => (decimal?)m.Amount) ?? 0m);

            ViewBag.OtherBranches = await _context.Branches
                .Where(b => b.Id != id && b.IsActive)
                .OrderByDescending(b => b.IsMainBranch)
                .ThenBy(b => b.Name)
                .ToListAsync();

            ViewBag.Categories = await _context.Categories.OrderBy(c => c.Name).ToListAsync();

            return View(branch);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Branches.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CopyPrices(int targetBranchId, int sourceBranchId, int? categoryId, decimal adjustmentPercent = 0m)
        {
            if (targetBranchId == sourceBranchId)
            {
                TempData["Message"] = "La sucursal origen y destino deben ser distintas.";
                return RedirectToAction(nameof(Details), new { id = targetBranchId });
            }

            var sourceQuery = _context.BranchProducts
                .Include(bp => bp.Product)
                    .ThenInclude(p => p!.SubCategory)
                .AsNoTracking()
                .Where(bp => bp.BranchId == sourceBranchId);

            if (categoryId.HasValue)
            {
                sourceQuery = sourceQuery.Where(bp => bp.Product != null && bp.Product.SubCategory != null && bp.Product.SubCategory.CategoryId == categoryId.Value);
            }

            var sourceItems = await sourceQuery.ToListAsync();
            var targetItems = await _context.BranchProducts
                .Where(bp => bp.BranchId == targetBranchId)
                .ToDictionaryAsync(bp => bp.ProductId);

            decimal multiplier = 1m + (adjustmentPercent / 100m);
            var now = DateTime.Now;
            int updatedCount = 0;

            foreach (var src in sourceItems)
            {
                decimal newPrice = Math.Round(src.Price * multiplier, 2);
                if (targetItems.TryGetValue(src.ProductId, out var dest))
                {
                    if (dest.Price != newPrice || dest.BaseCost != src.BaseCost)
                    {
                        dest.BaseCost = src.BaseCost;
                        dest.ProfitMargin = src.ProfitMargin;
                        dest.InternalTax = src.InternalTax;
                        dest.Price = newPrice;
                        dest.NeedsLabelPrint = true;
                        dest.LastModified = now;
                        updatedCount++;

                        _context.ProductPrices.Add(new ProductPrice
                        {
                            ProductId = src.ProductId,
                            BranchId = targetBranchId,
                            BaseCost = dest.BaseCost,
                            ProfitMargin = dest.ProfitMargin,
                            InternalTax = dest.InternalTax,
                            FinalPrice = dest.Price,
                            UpdateDate = now
                        });
                    }
                }
                else
                {
                    _context.BranchProducts.Add(new BranchProduct
                    {
                        BranchId = targetBranchId,
                        ProductId = src.ProductId,
                        Stock = 0,
                        MinimumStock = src.MinimumStock,
                        BaseCost = src.BaseCost,
                        ProfitMargin = src.ProfitMargin,
                        InternalTax = src.InternalTax,
                        Price = newPrice,
                        NeedsLabelPrint = newPrice > 0,
                        IsActiveInBranch = src.IsActiveInBranch,
                        LastModified = now
                    });
                    updatedCount++;
                }
            }

            await _context.SaveChangesAsync();
            TempData["Message"] = $"Se actualizaron {updatedCount} precios en la sucursal destino (ajuste {adjustmentPercent:+0.##;-0.##;0}%).";
            return RedirectToAction(nameof(Details), new { id = targetBranchId });
        }
    }
}
