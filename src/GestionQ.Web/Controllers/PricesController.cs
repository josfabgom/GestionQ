using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Config.View)]
    public class PricesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IBranchContextService _branchContext;

        public PricesController(ApplicationDbContext context, IBranchContextService branchContext)
        {
            _context = context;
            _branchContext = branchContext;
        }

        public async Task<IActionResult> Index(string? q, int? categoryId, int? subCategoryId, int? purchaseId, int? branchId, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;

            var accessibleBranches = await _branchContext.GetAccessibleBranchesAsync();
            int selectedBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(branchId);
            var selectedBranch = accessibleBranches.FirstOrDefault(b => b.Id == selectedBranchId)
                                 ?? accessibleBranches.FirstOrDefault();

            var query = _context.Products
                .AsNoTracking()
                .Include(p => p.SubCategory)
                    .ThenInclude(s => s!.Category)
                .Include(p => p.VatRate)
                .Where(p => !p.IsDepartment)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                bool isNum = int.TryParse(term, out int codeNum);
                query = query.Where(p => p.Name.Contains(term) ||
                                         (isNum && p.InternalCode == codeNum) ||
                                         p.InternalCode.ToString().Contains(term) ||
                                         (p.Barcode != null && p.Barcode.Contains(term)));
            }

            if (categoryId.HasValue)
                query = query.Where(p => p.SubCategory != null && p.SubCategory.CategoryId == categoryId);

            if (subCategoryId.HasValue)
                query = query.Where(p => p.SubCategoryId == subCategoryId);

            if (purchaseId.HasValue)
            {
                var productIdsInPurchase = await _context.PurchaseItems
                    .AsNoTracking()
                    .Where(pi => pi.PurchaseId == purchaseId.Value)
                    .Select(pi => pi.ProductId)
                    .Distinct()
                    .ToListAsync();

                query = query.Where(p => productIdsInPurchase.Contains(p.Id));
            }

            int totalItems = await query.CountAsync();
            var products = await query
                .OrderBy(p => p.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var pageProductIds = products.Select(p => p.Id).ToList();

            var branchProductMap = await _context.BranchProducts
                .AsNoTracking()
                .Where(bp => bp.BranchId == selectedBranchId && pageProductIds.Contains(bp.ProductId))
                .ToDictionaryAsync(bp => bp.ProductId);

            // Cargar solo el historial más reciente para los productos de esta página (evita traer miles de registros históricos)
            var recentHistoryRows = await _context.ProductPrices
                .AsNoTracking()
                .Where(pp => pageProductIds.Contains(pp.ProductId))
                .OrderByDescending(pp => pp.UpdateDate)
                .ToListAsync();

            var latestPriceMap = recentHistoryRows
                .GroupBy(pp => pp.ProductId)
                .ToDictionary(
                    g => g.Key,
                    g => g.FirstOrDefault(x => x.BranchId == selectedBranchId) ?? g.First());

            ViewBag.Branches = accessibleBranches;
            ViewBag.SelectedBranch = selectedBranch;
            ViewBag.SelectedBranchId = selectedBranchId;
            ViewBag.BranchProductMap = branchProductMap;
            ViewBag.LatestPriceMap = latestPriceMap;
            ViewBag.Categories = await _context.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
            ViewBag.VatRates = await _context.VatRates.AsNoTracking().ToListAsync();
            ViewBag.RecentPurchases = await _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                .Include(p => p.Branch)
                .OrderByDescending(p => p.Date)
                .Take(20)
                .ToListAsync();
            ViewBag.Pagination = new GestionQ.Web.Models.PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };

            return View(products);
        }

        public async Task<IActionResult> Compare(string q, int? categoryId)
        {
            var branches = await _branchContext.GetAccessibleBranchesAsync();
            var branchIds = branches.Select(b => b.Id).ToList();

            var query = _context.Products
                .Include(p => p.SubCategory)
                    .ThenInclude(s => s!.Category)
                .Include(p => p.BranchProducts.Where(bp => branchIds.Contains(bp.BranchId)))
                .Where(p => !p.IsDepartment)
                .AsQueryable();

            if (!string.IsNullOrEmpty(q))
            {
                q = q.ToLower();
                query = query.Where(p => p.Name.ToLower().Contains(q) ||
                                         p.InternalCode.ToString().Contains(q) ||
                                         (p.Barcode != null && p.Barcode.Contains(q)));
            }

            if (categoryId.HasValue)
                query = query.Where(p => p.SubCategory != null && p.SubCategory.CategoryId == categoryId);

            ViewBag.Branches = branches;
            ViewBag.Categories = await _context.Categories.OrderBy(c => c.Name).ToListAsync();
            return View(await query.OrderBy(p => p.Name).Take(200).ToListAsync());
        }

        [HttpPost]
        public async Task<IActionResult> UpdateSingle(
            int productId,
            string cost,
            string margin,
            string tax,
            string finalPrice,
            int? vatRateId,
            int? branchId = null,
            bool applyToAllBranches = false)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            decimal dCost = decimal.TryParse(cost, culture, out var c) ? c : 0;
            decimal dMargin = decimal.TryParse(margin, culture, out var m) ? m : 0;
            decimal dTax = decimal.TryParse(tax, culture, out var t) ? t : 0;
            decimal dFinalPrice = decimal.TryParse(finalPrice, culture, out var f) ? f : -1;

            var product = await _context.Products.Include(p => p.VatRate).FirstOrDefaultAsync(p => p.Id == productId);
            if (product == null) return NotFound();

            if (vatRateId.HasValue)
            {
                product.VatRateId = vatRateId;
                product.VatRate = await _context.VatRates.FindAsync(vatRateId);
            }

            decimal vatRateValue = product.VatRate?.Rate ?? 0;
            decimal calculatedFinalPrice;

            if (dFinalPrice >= 0)
            {
                calculatedFinalPrice = Math.Round(dFinalPrice, 2);
                decimal costWithIva = dCost * (1 + (vatRateValue / 100));
                if (costWithIva > 0)
                {
                    dMargin = Math.Round((((calculatedFinalPrice - dTax) / costWithIva) - 1) * 100, 2);
                }
            }
            else
            {
                calculatedFinalPrice = Math.Round((dCost * (1 + (vatRateValue / 100))) * (1 + (dMargin / 100)) + dTax, 2);
            }

            var targetBranches = applyToAllBranches
                ? await _branchContext.GetAccessibleBranchesAsync()
                : new List<Branch>();

            if (!applyToAllBranches)
            {
                int resolvedBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(branchId);
                var single = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == resolvedBranchId);
                if (single != null) targetBranches.Add(single);
            }

            var now = DateTime.Now;
            foreach (var br in targetBranches)
            {
                var bp = await _context.BranchProducts
                    .FirstOrDefaultAsync(x => x.BranchId == br.Id && x.ProductId == productId);

                decimal oldPrice = bp?.Price ?? product.Price;
                if (bp == null)
                {
                    bp = new BranchProduct
                    {
                        BranchId = br.Id,
                        ProductId = productId,
                        Stock = 0,
                        MinimumStock = product.MinimumStock,
                        IsActiveInBranch = product.IsActive
                    };
                    _context.BranchProducts.Add(bp);
                }

                bp.BaseCost = dCost;
                bp.ProfitMargin = dMargin;
                bp.InternalTax = dTax;
                bp.Price = calculatedFinalPrice;
                bp.NeedsLabelPrint = true;
                bp.LastModified = now;

                _context.ProductPrices.Add(new ProductPrice
                {
                    ProductId = productId,
                    BranchId = br.Id,
                    BaseCost = dCost,
                    ProfitMargin = dMargin,
                    InternalTax = dTax,
                    FinalPrice = calculatedFinalPrice,
                    UpdateDate = now
                });

                if (oldPrice != calculatedFinalPrice)
                {
                    _context.ProductChangeLogs.Add(new ProductChangeLog
                    {
                        ProductId = productId,
                        BranchId = br.Id,
                        ProductName = product.Name,
                        ChangeDescription = $"[{br.Code}] Precio ({oldPrice:C2} -> {calculatedFinalPrice:C2})",
                        DateChanged = now,
                        DateSentToPos = null
                    });
                }

                if (br.IsMainBranch)
                {
                    product.Price = calculatedFinalPrice;
                    product.NeedsLabelPrint = true;
                }
            }

            if (product.IsPesable) product.SendToScale = true;
            product.LastModified = now;
            await _context.SaveChangesAsync();

            return Ok(new { finalPrice = calculatedFinalPrice.ToString("F2", culture), branchesUpdated = targetBranches.Count });
        }

        [HttpPost]
        public async Task<IActionResult> QuickBranchPrice(int productId, int branchId, string finalPrice)
        {
            if (!await _branchContext.CanAccessBranchAsync(branchId))
                return Forbid();

            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (!decimal.TryParse(finalPrice, culture, out var dPrice) || dPrice < 0)
                return BadRequest("Precio inválido.");

            var product = await _context.Products.Include(p => p.VatRate).FirstOrDefaultAsync(p => p.Id == productId);
            if (product == null) return NotFound();

            var branch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId);
            if (branch == null) return NotFound();

            var bp = await _context.BranchProducts.FirstOrDefaultAsync(x => x.BranchId == branchId && x.ProductId == productId);
            var now = DateTime.Now;
            decimal rounded = Math.Round(dPrice, 2);

            if (bp == null)
            {
                bp = new BranchProduct
                {
                    BranchId = branchId,
                    ProductId = productId,
                    Stock = 0,
                    MinimumStock = product.MinimumStock,
                    Price = rounded,
                    NeedsLabelPrint = true,
                    IsActiveInBranch = product.IsActive,
                    LastModified = now
                };
                _context.BranchProducts.Add(bp);
            }
            else
            {
                decimal vatRate = product.VatRate?.Rate ?? 0m;
                decimal costWithIva = bp.BaseCost * (1m + (vatRate / 100m));
                if (costWithIva > 0)
                {
                    bp.ProfitMargin = Math.Round((((rounded - bp.InternalTax) / costWithIva) - 1m) * 100m, 2);
                }
                bp.Price = rounded;
                bp.NeedsLabelPrint = true;
                bp.LastModified = now;
            }

            _context.ProductPrices.Add(new ProductPrice
            {
                ProductId = productId,
                BranchId = branchId,
                BaseCost = bp.BaseCost,
                ProfitMargin = bp.ProfitMargin,
                InternalTax = bp.InternalTax,
                FinalPrice = rounded,
                UpdateDate = now
            });

            if (branch.IsMainBranch)
            {
                product.Price = rounded;
                product.NeedsLabelPrint = true;
            }
            product.LastModified = now;

            await _context.SaveChangesAsync();
            return Ok(new { finalPrice = rounded.ToString("F2", culture) });
        }

        [HttpPost]
        public async Task<IActionResult> BulkUpdate(
            int? categoryId,
            int? subCategoryId,
            decimal? percentage,
            string target,
            List<int>? targetBranchIds,
            int? returnBranchId)
        {
            if (!percentage.HasValue || percentage == 0)
                return RedirectToAction(nameof(Index), new { branchId = returnBranchId });

            var accessible = await _branchContext.GetAccessibleBranchesAsync();
            var accessibleIds = new HashSet<int>(accessible.Select(b => b.Id));

            var resolvedBranchIds = (targetBranchIds ?? new List<int>())
                .Where(id => accessibleIds.Contains(id))
                .Distinct()
                .ToList();

            if (resolvedBranchIds.Count == 0)
            {
                resolvedBranchIds.Add(await _branchContext.GetEffectiveWriteBranchIdAsync(returnBranchId));
            }

            var targetBranches = accessible.Where(b => resolvedBranchIds.Contains(b.Id)).ToList();

            var query = _context.Products
                .Include(p => p.VatRate)
                .Where(p => !p.IsDepartment)
                .AsQueryable();

            if (subCategoryId.HasValue)
                query = query.Where(p => p.SubCategoryId == subCategoryId);
            else if (categoryId.HasValue)
                query = query.Where(p => p.SubCategory != null && p.SubCategory.CategoryId == categoryId);

            var products = await query.ToListAsync();
            var productIds = products.Select(p => p.Id).ToList();

            var existingBranchProducts = await _context.BranchProducts
                .Where(bp => resolvedBranchIds.Contains(bp.BranchId) && productIds.Contains(bp.ProductId))
                .ToDictionaryAsync(bp => (bp.BranchId, bp.ProductId));

            decimal multiplier = 1 + (percentage.Value / 100);
            var now = DateTime.Now;

            foreach (var br in targetBranches)
            {
                foreach (var product in products)
                {
                    if (!existingBranchProducts.TryGetValue((br.Id, product.Id), out var bp))
                    {
                        bp = new BranchProduct
                        {
                            BranchId = br.Id,
                            ProductId = product.Id,
                            Stock = 0,
                            MinimumStock = product.MinimumStock,
                            Price = product.Price,
                            IsActiveInBranch = product.IsActive,
                            LastModified = now
                        };
                        _context.BranchProducts.Add(bp);
                    }

                    decimal cost = bp.BaseCost;
                    decimal margin = bp.ProfitMargin;
                    decimal tax = bp.InternalTax;
                    decimal vatRate = product.VatRate?.Rate ?? 0;

                    if (target == "cost")
                    {
                        cost = Math.Round(cost * multiplier, 2);
                        bp.Price = Math.Round((cost * (1 + (vatRate / 100))) * (1 + (margin / 100)) + tax, 2);
                    }
                    else if (target == "margin")
                    {
                        margin += percentage.Value;
                        bp.Price = Math.Round((cost * (1 + (vatRate / 100))) * (1 + (margin / 100)) + tax, 2);
                    }
                    else
                    {
                        bp.Price = Math.Round(bp.Price * multiplier, 2);
                        decimal costWithIva = cost * (1 + (vatRate / 100));
                        if (costWithIva > 0)
                        {
                            margin = Math.Round((((bp.Price - tax) / costWithIva) - 1) * 100, 2);
                        }
                    }

                    bp.BaseCost = cost;
                    bp.ProfitMargin = margin;
                    bp.InternalTax = tax;
                    bp.NeedsLabelPrint = true;
                    bp.LastModified = now;

                    if (br.IsMainBranch)
                    {
                        product.Price = bp.Price;
                        product.NeedsLabelPrint = true;
                    }
                    if (product.IsPesable) product.SendToScale = true;
                    product.LastModified = now;

                    _context.ProductPrices.Add(new ProductPrice
                    {
                        ProductId = product.Id,
                        BranchId = br.Id,
                        BaseCost = cost,
                        ProfitMargin = margin,
                        InternalTax = tax,
                        FinalPrice = bp.Price,
                        UpdateDate = now
                    });
                }
            }

            await _context.SaveChangesAsync();
            TempData["Message"] = $"Se actualizaron {products.Count} productos en {targetBranches.Count} sucursal(es).";
            return RedirectToAction(nameof(Index), new { branchId = returnBranchId ?? resolvedBranchIds.FirstOrDefault() });
        }

        public async Task<IActionResult> History(int id)
        {
            var product = await _context.Products
                .Include(p => p.PriceHistory)
                    .ThenInclude(ph => ph.Branch)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (product == null) return NotFound();
            return View(product);
        }
    }
}
