using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Domain.Entities;
using GestionQ.Web.Models;
using GestionQ.Web.Services;
using GestionQ.Domain.Constants;
using ExcelDataReader;
using System.Data;
using System.IO;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Products.View)]
    public class ProductsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly IBranchContextService _branchContext;
        private readonly IStockService _stockService;
        private readonly IBarcodeLookupService _barcodeLookup;

        public ProductsController(
            ApplicationDbContext context,
            IWebHostEnvironment env,
            IBranchContextService branchContext,
            IStockService stockService,
            IBarcodeLookupService barcodeLookup)
        {
            _context = context;
            _env = env;
            _branchContext = branchContext;
            _stockService = stockService;
            _barcodeLookup = barcodeLookup;
        }

        private async Task<(bool Exists, int? ProductId, string? ProductName, string? Message)> FindBarcodeConflictAsync(string? barcode, int? excludeProductId = null)
        {
            string clean = (barcode ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clean))
                return (false, null, null, null);

            var existing = await _context.Products
                .AsNoTracking()
                .Where(p => (!excludeProductId.HasValue || p.Id != excludeProductId.Value)
                         && (p.Barcode == clean || p.InternalCode.ToString() == clean))
                .Select(p => new { p.Id, p.Name, p.InternalCode })
                .FirstOrDefaultAsync();

            if (existing != null)
            {
                return (true, existing.Id, existing.Name,
                    $"El código de barras \"{clean}\" ya pertenece al artículo \"{existing.Name}\" (#{existing.InternalCode:D5}).");
            }

            var existingPres = await _context.ProductPresentations
                .AsNoTracking()
                .Include(pr => pr.Product)
                .Where(pr => (!excludeProductId.HasValue || pr.ProductId != excludeProductId.Value)
                          && pr.Barcode == clean)
                .Select(pr => new { pr.ProductId, pr.Name, ProductName = pr.Product != null ? pr.Product.Name : pr.Name })
                .FirstOrDefaultAsync();

            if (existingPres != null)
            {
                return (true, existingPres.ProductId, existingPres.ProductName,
                    $"El código de barras \"{clean}\" ya pertenece a la presentación \"{existingPres.Name}\" de \"{existingPres.ProductName}\".");
            }

            return (false, null, null, null);
        }

        [HttpGet]
        public async Task<IActionResult> CheckBarcode(string? barcode, int? excludeProductId = null)
        {
            var conflict = await FindBarcodeConflictAsync(barcode, excludeProductId);
            return Json(new
            {
                exists = conflict.Exists,
                existingId = conflict.ProductId,
                existingName = conflict.ProductName,
                message = conflict.Message
            });
        }

        [HttpGet]
        public async Task<IActionResult> LookupBarcode(string barcode)
        {
            string clean = (barcode ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clean))
                return Json(new { found = false, message = "Ingresá un código de barras." });

            var conflict = await FindBarcodeConflictAsync(clean);
            if (conflict.Exists)
            {
                return Json(new
                {
                    existsLocally = true,
                    existingId = conflict.ProductId,
                    existingName = conflict.ProductName,
                    message = conflict.Message
                });
            }

            var ext = await _barcodeLookup.LookupExternalAsync(clean);
            return Json(new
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
        public async Task<IActionResult> GenerateUniqueBarcode()
        {
            var rand = new Random();
            string code;
            bool exists;
            do
            {
                // Generate a random 8-10 digit number
                code = rand.Next(10000000, 999999999).ToString();
                
                // Check if it exists in Products or Presentations
                exists = await _context.Products.AnyAsync(p => p.Barcode == code || p.InternalCode.ToString() == code) ||
                         await _context.ProductPresentations.AnyAsync(p => p.Barcode == code);
            } while (exists);

            return Json(new { code = code });
        }

        public async Task<IActionResult> Index(string? q, int? categoryId, string? stockFilter, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;

            var currentBranch = await _branchContext.GetCurrentBranchAsync();
            var accessibleBranches = await _branchContext.GetAccessibleBranchesAsync();

            var query = _context.Products
                .AsNoTracking()
                .Include(p => p.SubCategory)
                    .ThenInclude(s => s!.Category)
                .Include(p => p.BranchProducts)
                    .ThenInclude(bp => bp.Branch)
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
            {
                query = query.Where(p => p.SubCategory != null && p.SubCategory.CategoryId == categoryId.Value);
            }

            if (stockFilter == "low")
            {
                if (currentBranch != null)
                    query = query.Where(p => p.IsActive && p.BranchProducts.Any(bp => bp.BranchId == currentBranch.Id && bp.Stock <= bp.MinimumStock));
                else
                    query = query.Where(p => p.IsActive && p.Stock <= p.MinimumStock);
            }
            else if (stockFilter == "out")
            {
                if (currentBranch != null)
                    query = query.Where(p => p.IsActive && p.BranchProducts.Any(bp => bp.BranchId == currentBranch.Id && bp.Stock <= 0));
                else
                    query = query.Where(p => p.IsActive && p.Stock <= 0);
            }
            else if (stockFilter == "inactive")
            {
                query = query.Where(p => !p.IsActive);
            }

            int totalItems = await query.CountAsync();
            var items = await query
                .OrderByDescending(p => p.CreationDate)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = q;
            ViewBag.CategoryId = categoryId;
            ViewBag.StockFilter = stockFilter;
            ViewBag.Categories = await _context.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
            ViewBag.CurrentBranch = currentBranch;
            ViewBag.CurrentBranchId = currentBranch?.Id;
            ViewBag.AccessibleBranches = accessibleBranches;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };
            return View(items);
        }

        [HttpGet]
        public async Task<IActionResult> Search(string q)
        {
            if (string.IsNullOrEmpty(q)) return Ok(new List<object>());

            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();
            var products = await _context.Products
                .AsNoTracking()
                .Include(p => p.BranchProducts)
                .Include(p => p.VatRate)
                .Where(p => p.IsActive && (p.Name.Contains(q) || (p.Barcode != null && p.Barcode.Contains(q)) || p.InternalCode.ToString().Contains(q)))
                .Take(12)
                .ToListAsync();

            var productIds = products.Select(p => p.Id).ToList();
            var latestCosts = await _context.ProductPrices
                .AsNoTracking()
                .Where(pp => productIds.Contains(pp.ProductId))
                .OrderByDescending(pp => pp.UpdateDate)
                .ToListAsync();

            var costMap = latestCosts
                .GroupBy(pp => pp.ProductId)
                .ToDictionary(g => g.Key, g => g.First().BaseCost);

            var result = products.Select(p =>
            {
                var bp = currentBranchId.HasValue
                    ? p.BranchProducts.FirstOrDefault(x => x.BranchId == currentBranchId.Value)
                    : p.BranchProducts.FirstOrDefault();

                decimal baseCost = bp != null && bp.BaseCost > 0
                    ? bp.BaseCost
                    : (costMap.TryGetValue(p.Id, out var c) ? c : 0m);

                return new
                {
                    p.Id,
                    p.Name,
                    p.Barcode,
                    p.InternalCode,
                    Price = bp != null ? bp.Price : p.Price,
                    Stock = bp != null ? bp.Stock : p.Stock,
                    BaseCost = baseCost,
                    VatRate = p.VatRate?.Rate ?? 21m,
                    p.IsPesable
                };
            });

            return Ok(result);
        }

        [HttpGet]
        [Authorize(Policy = Permissions.Products.Create)]
        public async Task<IActionResult> GenerateBarcode()
        {
            var random = new Random();
            string barcode = "";
            bool exists = true;
            while(exists)
            {
                // Generar EAN-13 interno (empieza con 20) + 10 digitos aleatorios = 12 digitos base
                string baseCode = "20" + random.NextInt64(1000000000L, 9999999999L).ToString();
                int sum = 0;
                for (int i = 0; i < 12; i++)
                {
                    int digit = int.Parse(baseCode[i].ToString());
                    sum += (i % 2 == 0) ? digit : digit * 3;
                }
                int checkDigit = (10 - (sum % 10)) % 10;
                barcode = baseCode + checkDigit.ToString();
                
                exists = await _context.Products.AnyAsync(p => p.Barcode == barcode || p.InternalCode.ToString() == barcode)
                      || await _context.ProductPresentations.AnyAsync(pr => pr.Barcode == barcode);
            }
            return Ok(new { barcode });
        }

        [Authorize(Policy = Permissions.Products.Create)]
        public async Task<IActionResult> Create()
        {
            ViewBag.Categories = await _context.Categories.ToListAsync();
            ViewBag.VatRates = await _context.VatRates.Where(v => v.IsActive).ToListAsync();
            return View(new ProductViewModel());
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Products.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(ProductViewModel model)
        {
            model.Barcode = string.IsNullOrWhiteSpace(model.Barcode) ? null : model.Barcode.Trim();

            if (ModelState.IsValid)
            {
                if (!string.IsNullOrEmpty(model.Barcode))
                {
                    var conflict = await FindBarcodeConflictAsync(model.Barcode);
                    if (conflict.Exists)
                    {
                        ModelState.AddModelError("Barcode", conflict.Message ?? "El código de barras ya pertenece a otro artículo o presentación.");
                    }
                }

                // Check again if we added errors
                if (ModelState.IsValid)
                {
                    var product = new Product
                    {
                        Barcode = model.Barcode,
                        Name = model.Name,
                        ShortDescriptionScale = model.ShortDescriptionScale,
                        SubCategoryId = model.SubCategoryId,
                        IsPesable = model.IsPesable,
                        IsFractionable = model.IsFractionable,
                        SendToScale = model.SendToScale,
                        IsScaleNovelty = model.SendToScale,
                        Price = model.Price,
                        Stock = model.Stock,
                        MinimumStock = model.MinimumStock,
                        VatRateId = model.VatRateId,
                        IsActive = model.IsActive,
                        ExpirationDays = model.ExpirationDays,
                        CreationDate = DateTime.Now,
                        NeedsLabelPrint = true
                    };

                    int maxCode = await _context.Products.AnyAsync() ? await _context.Products.MaxAsync(p => p.InternalCode) : 0;
                    product.InternalCode = maxCode + 1;

                    if (model.ImageFile != null)
                    {
                        string folder = Path.Combine(_env.WebRootPath, "images", "products");
                        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                        string fileName = $"{product.InternalCode}_{Guid.NewGuid()}{Path.GetExtension(model.ImageFile.FileName)}";
                        string filePath = Path.Combine(folder, fileName);

                        using (var stream = new FileStream(filePath, FileMode.Create))
                        {
                            await model.ImageFile.CopyToAsync(stream);
                        }
                        product.ImageUrl = $"/images/products/{fileName}";
                    }
                    else if (!string.IsNullOrWhiteSpace(model.ImageUrl))
                    {
                        var savedImg = await _barcodeLookup.DownloadProductImageAsync(model.ImageUrl, _env.WebRootPath, product.InternalCode);
                        if (!string.IsNullOrEmpty(savedImg))
                        {
                            product.ImageUrl = savedImg;
                        }
                    }

                    try
                    {
                        _context.Add(product);
                        await _context.SaveChangesAsync();
                    }
                    catch (DbUpdateException)
                    {
                        ModelState.AddModelError("Barcode", "No se pudo guardar: el código de barras ya está registrado en otro artículo.");
                        ViewBag.Categories = await _context.Categories.ToListAsync();
                        ViewBag.VatRates = await _context.VatRates.Where(v => v.IsActive).ToListAsync();
                        if (model.SubCategoryId.HasValue)
                        {
                            var subErr = await _context.SubCategories.FindAsync(model.SubCategoryId);
                            if (subErr != null)
                            {
                                ViewBag.SelectedCategoryId = subErr.CategoryId;
                                ViewBag.SubCategories = await _context.SubCategories.Where(s => s.CategoryId == subErr.CategoryId).ToListAsync();
                            }
                        }
                        return View(model);
                    }

                    int effectiveBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
                    await _stockService.EnsureProductInAllBranchesAsync(
                        product.Id,
                        initialPrice: model.Price,
                        initialStock: product.Stock,
                        initialStockBranchId: effectiveBranchId,
                        minimumStock: model.MinimumStock,
                        baseCost: model.BaseCost,
                        profitMargin: model.ProfitMargin,
                        internalTax: model.InternalTax);

                    if (product.Stock != 0)
                    {
                        var stockMovement = new StockMovement
                        {
                            Date = DateTime.Now,
                            ProductId = product.Id,
                            BranchId = effectiveBranchId,
                            Quantity = product.Stock,
                            Type = product.Stock > 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                            Concept = "Stock Inicial",
                            PreviousStock = 0,
                            NewStock = product.Stock
                        };
                        _context.StockMovements.Add(stockMovement);
                    }

                    var priceEntry = new ProductPrice
                    {
                        ProductId = product.Id,
                        BranchId = effectiveBranchId,
                        BaseCost = model.BaseCost,
                        ProfitMargin = model.ProfitMargin,
                        InternalTax = model.InternalTax,
                        FinalPrice = model.Price,
                        UpdateDate = DateTime.Now
                    };
                    _context.ProductPrices.Add(priceEntry);
                    await _context.SaveChangesAsync();
                    return RedirectToAction(nameof(Index));
                }
            }
            ViewBag.Categories = await _context.Categories.ToListAsync();
            ViewBag.VatRates = await _context.VatRates.Where(v => v.IsActive).ToListAsync();
            
            if (model.SubCategoryId.HasValue)
            {
                var sub = await _context.SubCategories.FindAsync(model.SubCategoryId);
                if (sub != null)
                {
                    ViewBag.SelectedCategoryId = sub.CategoryId;
                    ViewBag.SubCategories = await _context.SubCategories.Where(s => s.CategoryId == sub.CategoryId).ToListAsync();
                }
            }
            return View(model);
        }

        [Authorize(Policy = Permissions.Products.Edit)]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();

            var product = await _context.Products
                .Include(p => p.SubCategory)
                .Include(p => p.PriceHistory)
                .Include(p => p.Presentations)
                .Include(p => p.BranchProducts)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (product == null) return NotFound();

            int effectiveBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            var bp = product.BranchProducts.FirstOrDefault(x => x.BranchId == effectiveBranchId);
            var latestPrice = product.PriceHistory
                .Where(p => p.BranchId == effectiveBranchId)
                .OrderByDescending(p => p.UpdateDate)
                .FirstOrDefault()
                ?? product.PriceHistory.OrderByDescending(p => p.UpdateDate).FirstOrDefault();

            ViewBag.EditingBranch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == effectiveBranchId);

            var model = new ProductViewModel
            {
                Id = product.Id,
                InternalCode = product.InternalCode,
                Barcode = product.Barcode,
                Name = product.Name,
                ShortDescriptionScale = product.ShortDescriptionScale,
                SubCategoryId = product.SubCategoryId,
                IsPesable = product.IsPesable,
                IsFractionable = product.IsFractionable,
                SendToScale = product.SendToScale,
                BaseCost = bp != null && bp.BaseCost > 0 ? bp.BaseCost : (latestPrice?.BaseCost ?? 0),
                ProfitMargin = bp != null && (bp.ProfitMargin != 0 || bp.BaseCost > 0) ? bp.ProfitMargin : (latestPrice?.ProfitMargin ?? 0),
                InternalTax = bp != null ? bp.InternalTax : (latestPrice?.InternalTax ?? 0),
                Price = bp != null ? bp.Price : product.Price,
                Stock = bp != null ? bp.Stock : product.Stock,
                MinimumStock = bp != null ? bp.MinimumStock : product.MinimumStock,
                VatRateId = product.VatRateId,
                ImageUrl = product.ImageUrl,
                IsActive = product.IsActive,
                ExpirationDays = product.ExpirationDays,
                Presentations = product.Presentations?.Select(p => new ProductPresentationViewModel
                {
                    Id = p.Id,
                    ProductId = p.ProductId,
                    Name = p.Name,
                    Barcode = p.Barcode,
                    Quantity = p.Quantity,
                    Price = p.Price,
                    NeedsLabelPrint = p.NeedsLabelPrint,
                    IsBulk = p.IsBulk,
                    IsActive = p.IsActive
                }).ToList() ?? new List<ProductPresentationViewModel>()
            };

            ViewBag.Categories = await _context.Categories.ToListAsync();
            ViewBag.VatRates = await _context.VatRates.Where(v => v.IsActive).ToListAsync();
            
            if (product.SubCategoryId.HasValue)
            {
                var sub = await _context.SubCategories.FindAsync(product.SubCategoryId);
                if (sub != null)
                {
                    ViewBag.SelectedCategoryId = sub.CategoryId;
                    ViewBag.SubCategories = await _context.SubCategories.Where(s => s.CategoryId == sub.CategoryId).ToListAsync();
                }
            }

            return View(model);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Products.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, ProductViewModel model)
        {
            if (id != model.Id) return NotFound();

            model.Barcode = string.IsNullOrWhiteSpace(model.Barcode) ? null : model.Barcode.Trim();
            if (model.Presentations != null)
            {
                foreach (var pres in model.Presentations)
                {
                    pres.Barcode = (pres.Barcode ?? string.Empty).Trim();
                }
            }

            if (ModelState.IsValid)
            {
                if (!string.IsNullOrEmpty(model.Barcode))
                {
                    var conflict = await FindBarcodeConflictAsync(model.Barcode, id);
                    if (conflict.Exists)
                    {
                        ModelState.AddModelError("Barcode", conflict.Message ?? "El código de barras ya pertenece a otro artículo o presentación.");
                    }
                }

                bool existsInternal = await _context.Products.AnyAsync(p => p.Id != id && (p.InternalCode == model.InternalCode || p.Barcode == model.InternalCode.ToString())) ||
                                      await _context.ProductPresentations.AnyAsync(p => p.ProductId != id && p.Barcode == model.InternalCode.ToString());
                if (existsInternal)
                {
                    ModelState.AddModelError("InternalCode", "El código interno ya pertenece a otro producto.");
                }

                if (model.Presentations != null)
                {
                    foreach (var pres in model.Presentations)
                    {
                        if (!string.IsNullOrEmpty(pres.Barcode))
                        {
                            var presConflict = await FindBarcodeConflictAsync(pres.Barcode, id);
                            if (presConflict.Exists)
                            {
                                ModelState.AddModelError("", $"Presentación '{pres.Name}': {presConflict.Message}");
                            }

                            if (!string.IsNullOrEmpty(model.Barcode) && string.Equals(model.Barcode, pres.Barcode, StringComparison.OrdinalIgnoreCase))
                            {
                                ModelState.AddModelError("", $"La presentación '{pres.Name}' tiene el mismo código de barras que el producto principal.");
                            }
                        }
                    }

                    var duplicatePresBarcodes = model.Presentations
                        .Where(p => !string.IsNullOrEmpty(p.Barcode))
                        .GroupBy(p => p.Barcode, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Count() > 1)
                        .Select(g => g.Key)
                        .ToList();

                    foreach (var dup in duplicatePresBarcodes)
                    {
                        ModelState.AddModelError("", $"El código de barras {dup} está repetido en múltiples presentaciones.");
                    }
                }

                if (ModelState.IsValid)
                {
                    try
                    {
                    var product = await _context.Products
                        .Include(p => p.Presentations)
                        .FirstOrDefaultAsync(p => p.Id == id);
                    if (product == null) return NotFound();

                    // Sync Presentations
                    if (model.Presentations == null) model.Presentations = new List<ProductPresentationViewModel>();

                    // Remove missing ones
                    var toRemove = product.Presentations.Where(p => !model.Presentations.Any(m => m.Id == p.Id && m.Id != 0)).ToList();
                    foreach (var pres in toRemove)
                    {
                        _context.ProductPresentations.Remove(pres);
                    }

                    // Update or Add
                    foreach (var mPres in model.Presentations)
                    {
                        if (mPres.Id == 0)
                        {
                            product.Presentations.Add(new ProductPresentation
                            {
                                Name = mPres.Name,
                                Barcode = mPres.Barcode,
                                Quantity = mPres.Quantity,
                                Price = mPres.Price,
                                NeedsLabelPrint = mPres.NeedsLabelPrint,
                                IsBulk = mPres.IsBulk,
                                IsActive = mPres.IsActive
                            });
                        }
                        else
                        {
                            var existing = product.Presentations.FirstOrDefault(p => p.Id == mPres.Id);
                            if (existing != null)
                            {
                                existing.Name = mPres.Name;
                                existing.Barcode = mPres.Barcode;
                                existing.Quantity = mPres.Quantity;
                                existing.Price = mPres.Price;
                                existing.NeedsLabelPrint = mPres.NeedsLabelPrint;
                                existing.IsBulk = mPres.IsBulk;
                                existing.IsActive = mPres.IsActive;
                            }
                        }
                    }

                    int effectiveBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
                    var editingBranch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == effectiveBranchId);
                    var bp = await _stockService.GetOrCreateBranchProductAsync(effectiveBranchId, product.Id);

                    product.InternalCode = model.InternalCode;
                    product.Barcode = model.Barcode;
                    product.Name = model.Name;
                    product.ShortDescriptionScale = model.ShortDescriptionScale;
                    product.SubCategoryId = model.SubCategoryId;
                    product.IsPesable = model.IsPesable;
                    product.IsFractionable = model.IsFractionable;
                    product.SendToScale = model.SendToScale;
                    product.IsScaleNovelty = true;

                    if (bp.Stock != model.Stock)
                    {
                        var difference = model.Stock - bp.Stock;
                        await _stockService.AdjustStockAsync(
                            effectiveBranchId,
                            product.Id,
                            difference,
                            difference > 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                            $"Modificación desde ficha de producto ({editingBranch?.Code ?? "SUC"})",
                            saveChanges: false);
                    }

                    bp.BaseCost = model.BaseCost;
                    bp.ProfitMargin = model.ProfitMargin;
                    bp.InternalTax = model.InternalTax;
                    bp.Price = model.Price;
                    bp.MinimumStock = model.MinimumStock;
                    bp.NeedsLabelPrint = true;
                    bp.LastModified = DateTime.Now;

                    if (editingBranch?.IsMainBranch == true)
                    {
                        product.Price = model.Price;
                        product.MinimumStock = model.MinimumStock;
                        product.NeedsLabelPrint = true;
                    }
                    product.VatRateId = model.VatRateId;
                    product.IsActive = model.IsActive;
                    product.ExpirationDays = model.ExpirationDays;

                    var priceEntry = new ProductPrice
                    {
                        ProductId = product.Id,
                        BranchId = effectiveBranchId,
                        BaseCost = model.BaseCost,
                        ProfitMargin = model.ProfitMargin,
                        InternalTax = model.InternalTax,
                        FinalPrice = model.Price,
                        UpdateDate = DateTime.Now
                    };
                    _context.ProductPrices.Add(priceEntry);

                    if (model.ImageFile != null)
                    {
                        if (!string.IsNullOrEmpty(product.ImageUrl))
                        {
                            string oldPath = Path.Combine(_env.WebRootPath, product.ImageUrl.TrimStart('/'));
                            if (System.IO.File.Exists(oldPath)) System.IO.File.Delete(oldPath);
                        }

                        string folder = Path.Combine(_env.WebRootPath, "images", "products");
                        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                        string fileName = $"{product.InternalCode}_{Guid.NewGuid()}{Path.GetExtension(model.ImageFile.FileName)}";
                        string filePath = Path.Combine(folder, fileName);

                        using (var stream = new FileStream(filePath, FileMode.Create))
                        {
                            await model.ImageFile.CopyToAsync(stream);
                        }
                        product.ImageUrl = $"/images/products/{fileName}";
                    }

                    _context.Update(product);
                    await _context.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!ProductExists(model.Id)) return NotFound();
                    else throw;
                }
                catch (DbUpdateException)
                {
                    ModelState.AddModelError("Barcode", "No se pudo actualizar: el código de barras ya está registrado en otro artículo o presentación.");
                    ViewBag.Categories = await _context.Categories.ToListAsync();
                    ViewBag.VatRates = await _context.VatRates.Where(v => v.IsActive).ToListAsync();
                    if (model.SubCategoryId.HasValue)
                    {
                        var subErr = await _context.SubCategories.FindAsync(model.SubCategoryId);
                        if (subErr != null)
                        {
                            ViewBag.SelectedCategoryId = subErr.CategoryId;
                            ViewBag.SubCategories = await _context.SubCategories.Where(s => s.CategoryId == subErr.CategoryId).ToListAsync();
                        }
                    }
                    return View(model);
                }
                return RedirectToAction(nameof(Index));
                }
            }
            ViewBag.Categories = await _context.Categories.ToListAsync();
            ViewBag.VatRates = await _context.VatRates.Where(v => v.IsActive).ToListAsync();
            
            if (model.SubCategoryId.HasValue)
            {
                var sub = await _context.SubCategories.FindAsync(model.SubCategoryId);
                if (sub != null)
                {
                    ViewBag.SelectedCategoryId = sub.CategoryId;
                    ViewBag.SubCategories = await _context.SubCategories.Where(s => s.CategoryId == sub.CategoryId).ToListAsync();
                }
            }
            return View(model);
        }

        [Authorize(Policy = Permissions.Products.Create)]
        public async Task<IActionResult> Duplicate(int? id)
        {
            if (id == null) return NotFound();

            var product = await _context.Products
                .Include(p => p.SubCategory)
                .Include(p => p.PriceHistory)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (product == null) return NotFound();

            var latestPrice = product.PriceHistory.OrderByDescending(p => p.UpdateDate).FirstOrDefault();

            var model = new ProductViewModel
            {
                Id = 0, // Id 0 para que se cree como nuevo
                InternalCode = 0, // Se asignará uno nuevo automáticamente en el POST
                Barcode = null, // Dejar vacío para evitar duplicados
                Name = product.Name + " (Copia)",
                ShortDescriptionScale = product.ShortDescriptionScale,
                SubCategoryId = product.SubCategoryId,
                IsPesable = product.IsPesable,
                IsFractionable = product.IsFractionable,
                SendToScale = product.SendToScale,
                BaseCost = latestPrice?.BaseCost ?? 0,
                ProfitMargin = latestPrice?.ProfitMargin ?? 0,
                InternalTax = latestPrice?.InternalTax ?? 0,
                Price = product.Price,
                Stock = product.Stock,
                MinimumStock = product.MinimumStock,
                VatRateId = product.VatRateId,
                ImageUrl = null, // No copiamos la imagen por defecto
                IsActive = product.IsActive,
                ExpirationDays = product.ExpirationDays
            };

            ViewBag.Categories = await _context.Categories.ToListAsync();
            ViewBag.VatRates = await _context.VatRates.Where(v => v.IsActive).ToListAsync();
            
            if (product.SubCategoryId.HasValue)
            {
                var sub = await _context.SubCategories.FindAsync(product.SubCategoryId);
                if (sub != null)
                {
                    ViewBag.SelectedCategoryId = sub.CategoryId;
                    ViewBag.SubCategories = await _context.SubCategories.Where(s => s.CategoryId == sub.CategoryId).ToListAsync();
                }
            }

            return View("Create", model);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Products.Delete)]
        public async Task<IActionResult> Delete(int id)
        {
            var product = await _context.Products.FindAsync(id);
            if (product != null)
            {
                bool hasSales = await _context.SaleItems.AnyAsync(si => si.ProductId == id);
                if (hasSales)
                {
                    TempData["Error"] = "No se puede eliminar el producto porque tiene ventas relacionadas.";
                    return RedirectToAction(nameof(Index));
                }

                if (!string.IsNullOrEmpty(product.ImageUrl))
                {
                    string path = Path.Combine(_env.WebRootPath, product.ImageUrl.TrimStart('/'));
                    if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                }
                _context.Products.Remove(product);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }

        [Authorize(Policy = Permissions.Products.Edit)]
        public async Task<IActionResult> Movements(int? id)
        {
            if (id == null) return NotFound();

            var product = await _context.Products.FindAsync(id);
            if (product == null) return NotFound();

            var movements = await _context.StockMovements
                .Where(m => m.ProductId == id)
                .OrderByDescending(m => m.Date)
                .ToListAsync();

            ViewBag.Product = product;
            return View(movements);
        }

        [Authorize(Policy = Permissions.Products.Edit)]
        public async Task<IActionResult> Adjustment(int? id)
        {
            if (id == null) return NotFound();
            var product = await _context.Products.FindAsync(id);
            if (product == null) return NotFound();
            return View(product);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Products.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Adjustment(int id, decimal quantity, string concept)
        {
            var product = await _context.Products.FindAsync(id);
            if (product == null) return NotFound();

            decimal previousStock = product.Stock;
            product.Stock += quantity;
            _context.Update(product);

            var movement = new StockMovement
            {
                Date = DateTime.Now,
                ProductId = id,
                Quantity = quantity,
                Type = quantity >= 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut,
                Concept = concept ?? "Ajuste Manual",
                PreviousStock = previousStock,
                NewStock = product.Stock
            };
            _context.StockMovements.Add(movement);

            await _context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        public async Task<IActionResult> PurchaseSuggestions()
        {
            var products = await _context.Products
                .Include(p => p.SubCategory)
                    .ThenInclude(s => s.Category)
                .Where(p => p.IsActive && p.Stock <= p.MinimumStock && p.MinimumStock > 0)
                .OrderBy(p => p.Stock / p.MinimumStock) // Show most critical first
                .ToListAsync();

            return View(products);
        }

        [Authorize(Policy = Permissions.Products.Create)]
        public IActionResult Import()
        {
            return View();
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Products.Create)]
        public async Task<IActionResult> UploadExcel(IFormFile file)
        {
            if (file == null || file.Length == 0)
            {
                ModelState.AddModelError("", "Seleccione un archivo válido.");
                return View("Import");
            }

            var tempFolder = Path.Combine(_env.WebRootPath, "temp");
            if (!Directory.Exists(tempFolder)) Directory.CreateDirectory(tempFolder);

            var tempFilePath = Path.Combine(tempFolder, $"{Guid.NewGuid()}{Path.GetExtension(file.FileName)}");

            using (var stream = new FileStream(tempFilePath, FileMode.Create))
            {
                await file.CopyToAsync(stream);
            }

            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            var model = new ImportMappingViewModel { TempFilePath = tempFilePath };

            using (var stream = System.IO.File.Open(tempFilePath, FileMode.Open, FileAccess.Read))
            using (var reader = ExcelReaderFactory.CreateReader(stream))
            {
                var result = reader.AsDataSet(new ExcelDataSetConfiguration()
                {
                    ConfigureDataTable = (_) => new ExcelDataTableConfiguration()
                    {
                        UseHeaderRow = true
                    }
                });

                if (result.Tables.Count > 0)
                {
                    var table = result.Tables[0];

                    for (int i = 0; i < table.Columns.Count; i++)
                    {
                        model.Mappings.Add(new ColumnMapping
                        {
                            ExcelColumnIndex = i,
                            ExcelColumnName = table.Columns[i].ColumnName,
                            SystemProperty = "" // Ignorar por defecto
                        });
                    }

                    int rowsToSample = Math.Min(3, table.Rows.Count);
                    for (int r = 0; r < rowsToSample; r++)
                    {
                        var rowValues = new List<string>();
                        for (int c = 0; c < table.Columns.Count; c++)
                        {
                            rowValues.Add(table.Rows[r][c]?.ToString() ?? "");
                        }
                        model.SampleRows.Add(rowValues);
                    }
                }
            }

            return View("Mapping", model);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Products.Create)]
        public async Task<IActionResult> ProcessImport(ImportMappingViewModel model)
        {
            if (string.IsNullOrEmpty(model.TempFilePath) || !System.IO.File.Exists(model.TempFilePath))
            {
                TempData["Error"] = "Archivo temporal no encontrado.";
                return RedirectToAction(nameof(Index));
            }

            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            using (var stream = System.IO.File.Open(model.TempFilePath, FileMode.Open, FileAccess.Read))
            using (var reader = ExcelReaderFactory.CreateReader(stream))
            {
                var result = reader.AsDataSet(new ExcelDataSetConfiguration()
                {
                    ConfigureDataTable = (_) => new ExcelDataTableConfiguration()
                    {
                        UseHeaderRow = true
                    }
                });

                if (result.Tables.Count > 0)
                {
                    try 
                    {
                        var table = result.Tables[0];
                        int newProducts = 0;
                        int updatedProducts = 0;

                        if (model.Mappings == null) model.Mappings = new List<GestionQ.Web.Models.ColumnMapping>();

                        var nameCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "Name");
                        var supplierCodeCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "SupplierCode");
                        var internalCodeCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "InternalCode");
                        var priceCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "Price");
                        var stockCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "Stock");
                        var barcodeCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "Barcode");
                        
                        var isActiveCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "IsActive");
                        var categoryNameCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "CategoryName");
                        var subCategoryNameCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "SubCategoryName");
                        var isPesableCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "IsPesable");
                        var isFractionableCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "IsFractionable");
                        var sendToScaleCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "SendToScale");
                        var expirationDaysCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "ExpirationDays");
                        var minimumStockCol = model.Mappings.FirstOrDefault(m => m.SystemProperty == "MinimumStock");

                        var existingProductsList = await _context.Products
                            .Where(p => p.SupplierCode != null && p.SupplierCode != "")
                            .ToListAsync();
                        
                        var existingProductsBySupplier = existingProductsList
                            .GroupBy(p => p.SupplierCode)
                            .ToDictionary(g => g.Key, g => g.First());

                        var allExistingBarcodes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        foreach (var pb in await _context.Products.AsNoTracking()
                            .Where(p => p.Barcode != null && p.Barcode != "")
                            .Select(p => new { p.Id, p.Barcode })
                            .ToListAsync())
                        {
                            var bTrim = pb.Barcode!.Trim();
                            if (!string.IsNullOrEmpty(bTrim)) allExistingBarcodes[bTrim] = pb.Id;
                        }
                        foreach (var prb in await _context.ProductPresentations.AsNoTracking()
                            .Where(pr => pr.Barcode != null && pr.Barcode != "")
                            .Select(pr => new { pr.ProductId, pr.Barcode })
                            .ToListAsync())
                        {
                            var bTrim = prb.Barcode.Trim();
                            if (!string.IsNullOrEmpty(bTrim)) allExistingBarcodes[bTrim] = prb.ProductId;
                        }

                        var allCategories = await _context.Categories.Include(c => c.SubCategories).ToListAsync();
                        int skippedDuplicateBarcodes = 0;
                        var duplicateSamples = new List<string>();

                        int maxInternalCode = await _context.Products.AnyAsync() ? await _context.Products.MaxAsync(p => p.InternalCode) : 0;
                        int tempNewIdCounter = -1;
                        foreach (DataRow row in table.Rows)
                        {
                            string GetRowValue(GestionQ.Web.Models.ColumnMapping col)
                            {
                                if (col == null) return null;
                                if (col.ExcelColumnIndex < 0 || col.ExcelColumnIndex >= row.ItemArray.Length) return null;
                                return row[col.ExcelColumnIndex]?.ToString();
                            }

                            string supplierCode = GetRowValue(supplierCodeCol);
                            string name = GetRowValue(nameCol) ?? "Producto Sin Nombre";
                            
                            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(supplierCode)) continue;

                            decimal ParseDecimal(string val)
                            {
                                if (string.IsNullOrWhiteSpace(val)) return 0;
                                val = val.Replace("$", "").Trim();
                                if (decimal.TryParse(val, System.Globalization.NumberStyles.Any, new System.Globalization.CultureInfo("es-AR"), out decimal parsedEs))
                                    return parsedEs;
                                if (decimal.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal parsedInv))
                                    return parsedInv;
                                return 0;
                            }

                            bool ParseBool(string val, bool defaultValue)
                            {
                                if (string.IsNullOrWhiteSpace(val)) return defaultValue;
                                var v = val.Trim().ToLowerInvariant();
                                return v == "1" || v == "si" || v == "sí" || v == "s" || v == "true" || v == "verdadero" || v == "x";
                            }

                            int ParseInt(string val, int defaultValue = 0)
                            {
                                if (string.IsNullOrWhiteSpace(val)) return defaultValue;
                                if (int.TryParse(val.Trim(), out int res)) return res;
                                return defaultValue;
                            }

                            decimal price = ParseDecimal(GetRowValue(priceCol));
                            decimal stock = ParseDecimal(GetRowValue(stockCol));
                            string? rawBarcode = GetRowValue(barcodeCol);
                            string? barcode = string.IsNullOrWhiteSpace(rawBarcode) ? null : rawBarcode.Trim();

                            string catName = GetRowValue(categoryNameCol)?.Trim();
                            string subCatName = GetRowValue(subCategoryNameCol)?.Trim();

                            SubCategory assignedSubCategory = null;

                            if (!string.IsNullOrWhiteSpace(catName) || !string.IsNullOrWhiteSpace(subCatName))
                            {
                                Category category = null;
                                if (!string.IsNullOrWhiteSpace(catName))
                                {
                                    category = allCategories.FirstOrDefault(c => c.Name.Equals(catName, StringComparison.OrdinalIgnoreCase));
                                    if (category == null)
                                    {
                                        category = new Category { Name = catName };
                                        _context.Categories.Add(category);
                                        allCategories.Add(category);
                                    }
                                }

                                if (!string.IsNullOrWhiteSpace(subCatName))
                                {
                                    if (category != null)
                                    {
                                        assignedSubCategory = category.SubCategories?.FirstOrDefault(s => s.Name.Equals(subCatName, StringComparison.OrdinalIgnoreCase));
                                        if (assignedSubCategory == null)
                                        {
                                            assignedSubCategory = new SubCategory { Name = subCatName, Category = category };
                                            _context.SubCategories.Add(assignedSubCategory);
                                            category.SubCategories?.Add(assignedSubCategory);
                                        }
                                    }
                                    else
                                    {
                                        assignedSubCategory = allCategories.SelectMany(c => c.SubCategories ?? new List<SubCategory>()).FirstOrDefault(s => s.Name.Equals(subCatName, StringComparison.OrdinalIgnoreCase));
                                        if (assignedSubCategory == null)
                                        {
                                            category = allCategories.FirstOrDefault(c => c.Name.Equals("General", StringComparison.OrdinalIgnoreCase));
                                            if (category == null)
                                            {
                                                category = new Category { Name = "General" };
                                                _context.Categories.Add(category);
                                                allCategories.Add(category);
                                            }
                                            assignedSubCategory = new SubCategory { Name = subCatName, Category = category };
                                            _context.SubCategories.Add(assignedSubCategory);
                                            category.SubCategories?.Add(assignedSubCategory);
                                        }
                                    }
                                }
                                else if (category != null)
                                {
                                    assignedSubCategory = category.SubCategories?.FirstOrDefault(s => s.Name.Equals(catName, StringComparison.OrdinalIgnoreCase));
                                    if (assignedSubCategory == null)
                                    {
                                        assignedSubCategory = new SubCategory { Name = catName, Category = category };
                                        _context.SubCategories.Add(assignedSubCategory);
                                        category.SubCategories?.Add(assignedSubCategory);
                                    }
                                }
                            }

                            Product product = null;
                            bool isNew = false;

                            if (!string.IsNullOrWhiteSpace(supplierCode) && existingProductsBySupplier.ContainsKey(supplierCode))
                            {
                                product = existingProductsBySupplier[supplierCode];
                                // Update
                                if (nameCol != null) product.Name = name;
                                if (priceCol != null) product.Price = price;
                                if (stockCol != null) product.Stock = stock;
                                if (barcodeCol != null)
                                {
                                    if (!string.IsNullOrEmpty(barcode) && allExistingBarcodes.TryGetValue(barcode, out int ownerId) && ownerId != product.Id)
                                    {
                                        skippedDuplicateBarcodes++;
                                        if (duplicateSamples.Count < 8) duplicateSamples.Add($"{barcode} ({name})");
                                    }
                                    else
                                    {
                                        if (!string.IsNullOrWhiteSpace(product.Barcode))
                                            allExistingBarcodes.Remove(product.Barcode.Trim());
                                        product.Barcode = barcode;
                                        if (!string.IsNullOrEmpty(barcode))
                                            allExistingBarcodes[barcode] = product.Id;
                                    }
                                }
                                
                                if (isActiveCol != null) product.IsActive = ParseBool(GetRowValue(isActiveCol), product.IsActive);
                                if (assignedSubCategory != null) product.SubCategory = assignedSubCategory;
                                if (isPesableCol != null) product.IsPesable = ParseBool(GetRowValue(isPesableCol), product.IsPesable);
                                if (isFractionableCol != null) product.IsFractionable = ParseBool(GetRowValue(isFractionableCol), product.IsFractionable);
                                if (sendToScaleCol != null) 
                                {
                                    product.SendToScale = ParseBool(GetRowValue(sendToScaleCol), product.SendToScale);
                                    product.IsScaleNovelty = true;
                                }
                                if (expirationDaysCol != null) product.ExpirationDays = ParseInt(GetRowValue(expirationDaysCol), product.ExpirationDays);
                                if (minimumStockCol != null) product.MinimumStock = ParseDecimal(GetRowValue(minimumStockCol));
                                
                                _context.Update(product);
                                updatedProducts++;
                                
                                if (priceCol != null)
                                {
                                    var priceEntry = new ProductPrice
                                    {
                                        ProductId = product.Id,
                                        FinalPrice = product.Price,
                                        UpdateDate = DateTime.Now
                                    };
                                    _context.ProductPrices.Add(priceEntry);
                                }
                            }
                            else
                            {
                                // Evitar crear artículo con código de barras duplicado (en BD o en el mismo Excel)
                                if (!string.IsNullOrEmpty(barcode) && allExistingBarcodes.ContainsKey(barcode))
                                {
                                    skippedDuplicateBarcodes++;
                                    if (duplicateSamples.Count < 8) duplicateSamples.Add($"{barcode} ({name})");
                                    continue;
                                }

                                // Create
                                maxInternalCode++;
                                product = new Product
                                {
                                    InternalCode = maxInternalCode,
                                    SupplierCode = supplierCode,
                                    Name = string.IsNullOrWhiteSpace(name) ? "Desconocido" : name,
                                    Price = price,
                                    Stock = stock,
                                    Barcode = barcode,
                                    CreationDate = DateTime.Now,
                                    IsActive = isActiveCol != null ? ParseBool(GetRowValue(isActiveCol), true) : true,
                                    NeedsLabelPrint = true,
                                    IsPesable = isPesableCol != null ? ParseBool(GetRowValue(isPesableCol), false) : false,
                                    IsFractionable = isFractionableCol != null ? ParseBool(GetRowValue(isFractionableCol), false) : false,
                                    SendToScale = sendToScaleCol != null ? ParseBool(GetRowValue(sendToScaleCol), false) : false,
                                    IsScaleNovelty = true,
                                    ExpirationDays = expirationDaysCol != null ? ParseInt(GetRowValue(expirationDaysCol), 0) : 0,
                                    MinimumStock = minimumStockCol != null ? ParseDecimal(GetRowValue(minimumStockCol)) : 0,
                                    SubCategory = assignedSubCategory
                                };
                                _context.Products.Add(product);
                                if (!string.IsNullOrEmpty(barcode))
                                {
                                    allExistingBarcodes[barcode] = tempNewIdCounter--;
                                }
                                
                                isNew = true;
                                newProducts++;
                            }
                        }
                        
                        await _context.SaveChangesAsync();
                        
                        // We need a second pass for new products prices
                        if (newProducts > 0)
                        {
                            var trackedNew = _context.ChangeTracker.Entries<Product>().Where(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Unchanged && e.Entity.PriceHistory.Count == 0).ToList();
                            foreach (var entry in trackedNew)
                            {
                                var p = entry.Entity;
                                _context.ProductPrices.Add(new ProductPrice
                                {
                                    ProductId = p.Id,
                                    FinalPrice = p.Price,
                                    UpdateDate = DateTime.Now
                                });
                            }
                            if (trackedNew.Any()) await _context.SaveChangesAsync();
                        }

                        TempData["Success"] = $"Importación finalizada. Se crearon {newProducts} productos y se actualizaron {updatedProducts} productos.";
                        if (skippedDuplicateBarcodes > 0)
                        {
                            string sampleText = duplicateSamples.Count > 0 ? $" Ejemplos: {string.Join(", ", duplicateSamples)}." : "";
                            TempData["Warning"] = $"Se omitieron {skippedDuplicateBarcodes} código(s) de barras duplicados porque ya pertenecen a otro artículo.{sampleText}";
                        }
                    }
                    catch (Exception ex)
                    {
                        return Content($"Error de importación: {ex.Message} \n {ex.StackTrace}");
                    }
                }
            }

            // Clean up
            try
            {
                if (System.IO.File.Exists(model.TempFilePath))
                    System.IO.File.Delete(model.TempFilePath);
            }
            catch { }

            return RedirectToAction(nameof(Index));
        }



        private bool ProductExists(int id)
        {
            return _context.Products.Any(e => e.Id == id);
        }
    }
}
