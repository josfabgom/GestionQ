using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;

using GestionQ.Domain.Constants;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Config.View)]
    public class SuppliersController : Controller
    {
        private readonly ApplicationDbContext _context;

        public SuppliersController(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<IActionResult> Index(string? q, string? statusFilter, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;

            var query = _context.Suppliers
                .AsNoTracking()
                .Include(s => s.TaxCondition)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(s => s.Name.Contains(term) ||
                                       (s.TaxId != null && s.TaxId.Contains(term)) ||
                                       (s.Email != null && s.Email.Contains(term)));
            }

            if (statusFilter == "active")
            {
                query = query.Where(s => s.IsActive);
            }
            else if (statusFilter == "inactive")
            {
                query = query.Where(s => !s.IsActive);
            }

            int totalItems = await query.CountAsync();
            var items = await query
                .OrderBy(s => s.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = q;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.Pagination = new Models.PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };
            return View(items);
        }

        public async Task<IActionResult> Details(int? id)
        {
            if (id == null) return NotFound();
            var supplier = await _context.Suppliers
                .Include(s => s.TaxCondition)
                .Include(s => s.Purchases.OrderByDescending(p => p.Date))
                .Include(s => s.Payments.OrderByDescending(p => p.Date))
                    .ThenInclude(p => p.PaymentMethod)
                .FirstOrDefaultAsync(m => m.Id == id);
            if (supplier == null) return NotFound();
            return View(supplier);
        }
        [Authorize(Policy = Permissions.Config.Create)]

        public async Task<IActionResult> Create()
        {
            ViewBag.TaxConditions = await _context.TaxConditions.Where(v => v.IsActive).ToListAsync();
            return View();
        }
        [HttpPost]
        [Authorize(Policy = Permissions.Config.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Supplier supplier)
        {
            if (ModelState.IsValid)
            {
                _context.Add(supplier);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }
            ViewBag.TaxConditions = await _context.TaxConditions.Where(v => v.IsActive).ToListAsync();
            return View(supplier);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Create)]
        public async Task<IActionResult> CreateAjax([FromBody] Supplier supplier)
        {
            if (ModelState.IsValid)
            {
                supplier.IsActive = true;
                _context.Add(supplier);
                await _context.SaveChangesAsync();
                return Json(new { success = true, id = supplier.Id, name = supplier.Name });
            }
            return Json(new { success = false, message = "Datos inválidos." });
        }
        [Authorize(Policy = Permissions.Config.Edit)]

        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();
            var supplier = await _context.Suppliers.FindAsync(id);
            if (supplier == null) return NotFound();
            ViewBag.TaxConditions = await _context.TaxConditions.Where(v => v.IsActive).ToListAsync();
            return View(supplier);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = Permissions.Config.Edit)]
        public async Task<IActionResult> Edit(int id, Supplier supplier)
        {
            if (id != supplier.Id) return NotFound();

            if (ModelState.IsValid)
            {
                try
                {
                    _context.Update(supplier);
                    await _context.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!SupplierExists(supplier.Id)) return NotFound();
                    else throw;
                }
                return RedirectToAction(nameof(Index));
            }
            return View(supplier);
        }
        [HttpPost]
        [Authorize(Policy = Permissions.Config.Delete)]
        public async Task<IActionResult> Delete(int id)
        {
            var supplier = await _context.Suppliers.FindAsync(id);
            if (supplier != null)
            {
                supplier.IsActive = false; // Soft delete
                _context.Update(supplier);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }

        private bool SupplierExists(int id)
        {
            return _context.Suppliers.Any(e => e.Id == id);
        }
    }
}
