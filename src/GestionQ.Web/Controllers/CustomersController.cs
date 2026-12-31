using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;
using GestionQ.Web.Models;

using GestionQ.Domain.Constants;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Customers.View)]
    public class CustomersController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _hostEnvironment;

        public CustomersController(ApplicationDbContext context, IWebHostEnvironment hostEnvironment)
        {
            _context = context;
            _hostEnvironment = hostEnvironment;
        }

        public async Task<IActionResult> Index(string? q, string? search, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;
            string term = !string.IsNullOrWhiteSpace(q) ? q.Trim() : (search?.Trim() ?? string.Empty);

            var query = _context.Customers
                .AsNoTracking()
                .Include(c => c.TaxCondition)
                .AsQueryable();

            if (!string.IsNullOrEmpty(term))
            {
                query = query.Where(c => c.Name.Contains(term) ||
                                       (c.InternalCode != null && c.InternalCode.Contains(term)) ||
                                       (c.Dni != null && c.Dni.Contains(term)) ||
                                       (c.Cuit != null && c.Cuit.Contains(term)));
            }

            int totalItems = await query.CountAsync();
            var items = await query
                .OrderBy(c => c.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = term;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };
            return View(items);
        }

        [Authorize(Policy = Permissions.Customers.Create)]
        public async Task<IActionResult> Create()
        {
            ViewBag.TaxConditions = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await _context.TaxConditions.Where(t => t.IsActive).ToListAsync(), "Id", "Name");
            return View(new CustomerViewModel());
        }
        [HttpGet]
        public async Task<IActionResult> LookupCuit(string cuit)
        {
            var arcaService = HttpContext.RequestServices.GetRequiredService<GestionQ.Infrastructure.Services.IElectronicInvoicingService>();
            var info = await arcaService.LookupCuitAsync(cuit);
            if (!info.Success)
            {
                return Json(new { success = false, message = info.ErrorMessage });
            }

            int? matchedTaxConditionId = null;
            var taxConditions = await _context.TaxConditions.Where(t => t.IsActive).ToListAsync();
            var targetLower = info.TaxCondition.ToLowerInvariant();
            var matched = taxConditions.FirstOrDefault(t =>
                (targetLower.Contains("inscripto") && t.Name.ToLower().Contains("inscripto")) ||
                (targetLower.Contains("monotribut") && t.Name.ToLower().Contains("monotribut")) ||
                (targetLower.Contains("exento") && t.Name.ToLower().Contains("exento")) ||
                (targetLower.Contains("consumidor") && t.Name.ToLower().Contains("consumidor")));
            if (matched != null) matchedTaxConditionId = matched.Id;

            return Json(new
            {
                success = true,
                cuit = info.Cuit,
                name = info.Name,
                address = info.Address,
                locality = info.Locality,
                taxCondition = info.TaxCondition,
                taxConditionId = matchedTaxConditionId
            });
        }
        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(CustomerViewModel model)
        {
            if (ModelState.IsValid)
            {
                // Generate autoincremental internal code
                int maxCode = 0;
                var codes = await _context.Customers.Select(c => c.InternalCode).ToListAsync();
                foreach (var codeStr in codes)
                {
                    if (int.TryParse(codeStr, out int code))
                    {
                        if (code > maxCode) maxCode = code;
                    }
                }
                string newCode = (maxCode + 1).ToString("D5");

                var customer = new Customer
                {
                    Name = model.Name,
                    Email = model.Email,
                    Phone = model.Phone,
                    Dni = model.Dni,
                    Cuit = model.Cuit,
                    TaxConditionId = model.TaxConditionId,
                    Address = model.Address,
                    Locality = model.Locality,
                    IsActive = model.IsActive,
                    InternalCode = newCode,
                    Balance = model.Balance
                };

                if (model.ImageFile != null)
                {
                    customer.ImageUrl = await SaveImage(model.ImageFile);
                }

                _context.Add(customer);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }
            return View(model);
        }
        [Authorize(Policy = Permissions.Customers.Edit)]

        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();
            var customer = await _context.Customers.FindAsync(id);
            if (customer == null) return NotFound();

            var model = new CustomerViewModel
            {
                Id = customer.Id,
                Name = customer.Name,
                Email = customer.Email,
                Phone = customer.Phone,
                Dni = customer.Dni,
                Cuit = customer.Cuit,
                TaxConditionId = customer.TaxConditionId,
                Address = customer.Address,
                Locality = customer.Locality,
                IsActive = customer.IsActive,
                InternalCode = customer.InternalCode,
                ImageUrl = customer.ImageUrl,
                Balance = customer.Balance
            };

            ViewBag.TaxConditions = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await _context.TaxConditions.Where(t => t.IsActive).ToListAsync(), "Id", "Name");
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = Permissions.Customers.Edit)]
        public async Task<IActionResult> Edit(int id, CustomerViewModel model)
        {
            if (id != model.Id) return NotFound();

            if (ModelState.IsValid)
            {
                try
                {
                    var customer = await _context.Customers.FindAsync(id);
                    if (customer == null) return NotFound();

                    customer.Name = model.Name;
                    customer.Email = model.Email;
                    customer.Phone = model.Phone;
                    customer.Dni = model.Dni;
                    customer.Cuit = model.Cuit;
                    customer.TaxConditionId = model.TaxConditionId;
                    customer.Address = model.Address;
                    customer.Locality = model.Locality;
                    customer.IsActive = model.IsActive;
                    customer.InternalCode = model.InternalCode;
                    customer.Balance = model.Balance;

                    if (model.ImageFile != null)
                    {
                        // Delete old image if exists
                        if (!string.IsNullOrEmpty(customer.ImageUrl))
                        {
                            var oldPath = Path.Combine(_hostEnvironment.WebRootPath, customer.ImageUrl.TrimStart('/'));
                            if (System.IO.File.Exists(oldPath)) System.IO.File.Delete(oldPath);
                        }
                        customer.ImageUrl = await SaveImage(model.ImageFile);
                    }

                    _context.Update(customer);
                    await _context.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!CustomerExists(model.Id)) return NotFound();
                    else throw;
                }
                return RedirectToAction(nameof(Index));
            }
            ViewBag.TaxConditions = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await _context.TaxConditions.Where(t => t.IsActive).ToListAsync(), "Id", "Name");
            return View(model);
        }

        private async Task<string> SaveImage(IFormFile imageFile)
        {
            string uniqueFileName = Guid.NewGuid().ToString() + "_" + imageFile.FileName;
            string uploadsFolder = Path.Combine(_hostEnvironment.WebRootPath, "images", "customers");
            string filePath = Path.Combine(uploadsFolder, uniqueFileName);
            using (var fileStream = new FileStream(filePath, FileMode.Create))
            {
                await imageFile.CopyToAsync(fileStream);
            }
            return "/images/customers/" + uniqueFileName;
        }
        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Delete)]
        public async Task<IActionResult> Delete(int id)
        {
            var customer = await _context.Customers.FindAsync(id);
            if (customer != null)
            {
                if (!string.IsNullOrEmpty(customer.ImageUrl))
                {
                    var path = Path.Combine(_hostEnvironment.WebRootPath, customer.ImageUrl.TrimStart('/'));
                    if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                }
                _context.Customers.Remove(customer);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }

        private bool CustomerExists(int id)
        {
            return _context.Customers.Any(e => e.Id == id);
        }
    }
}
