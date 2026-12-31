using GestionQ.Domain.Constants;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers.Api
{
    [Authorize]
    [ApiController]
    [Route("api/quick-search")]
    public class QuickSearchController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly IBranchContextService _branchContext;

        public QuickSearchController(ApplicationDbContext context, IBranchContextService branchContext)
        {
            _context = context;
            _branchContext = branchContext;
        }

        [HttpGet]
        public async Task<IActionResult> Search([FromQuery] string? q)
        {
            var term = (q ?? string.Empty).Trim();
            if (term.Length < 2)
            {
                return Ok(new { products = Array.Empty<object>(), customers = Array.Empty<object>(), sales = Array.Empty<object>(), suppliers = Array.Empty<object>() });
            }

            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();
            bool isAdmin = User.IsInRole("Admin");
            bool isNum = int.TryParse(term, out int numVal);

            // 1. Productos
            var products = new List<object>();
            if (isAdmin || User.HasClaim("Permission", Permissions.Products.View))
            {
                var prodRows = await _context.Products
                    .AsNoTracking()
                    .Include(p => p.BranchProducts)
                    .Where(p => !p.IsDepartment && (p.Name.Contains(term) || (isNum && p.InternalCode == numVal) || (p.Barcode != null && p.Barcode.Contains(term))))
                    .OrderBy(p => p.Name)
                    .Take(5)
                    .ToListAsync();

                foreach (var p in prodRows)
                {
                    var bp = currentBranchId.HasValue ? p.BranchProducts.FirstOrDefault(x => x.BranchId == currentBranchId.Value) : null;
                    products.Add(new
                    {
                        id = p.Id,
                        name = p.Name,
                        code = p.InternalCode.ToString("D5"),
                        price = bp?.Price ?? p.Price,
                        stock = bp?.Stock ?? p.Stock,
                        url = $"/Products/Edit/{p.Id}"
                    });
                }
            }

            // 2. Clientes
            var customers = new List<object>();
            if (isAdmin || User.HasClaim("Permission", Permissions.Customers.View))
            {
                var custRows = await _context.Customers
                    .AsNoTracking()
                    .Include(c => c.TaxCondition)
                    .Where(c => c.Name.Contains(term)
                        || (c.Dni != null && c.Dni.Contains(term))
                        || (c.Cuit != null && c.Cuit.Contains(term)))
                    .OrderBy(c => c.Name)
                    .Take(5)
                    .ToListAsync();

                foreach (var c in custRows)
                {
                    customers.Add(new
                    {
                        id = c.Id,
                        name = c.Name,
                        doc = !string.IsNullOrWhiteSpace(c.Cuit) ? $"CUIT {c.Cuit}" : (!string.IsNullOrWhiteSpace(c.Dni) ? $"DNI {c.Dni}" : (c.TaxCondition?.Name ?? "Cliente")),
                        balance = c.Balance,
                        url = $"/Customers/Edit/{c.Id}"
                    });
                }
            }

            // 3. Ventas y Comprobantes ARCA
            var sales = new List<object>();
            if (isAdmin || User.HasClaim("Permission", Permissions.Sales.View))
            {
                var salesQuery = _context.Sales
                    .AsNoTracking()
                    .Include(s => s.Customer)
                    .Include(s => s.PointOfSale)
                    .Include(s => s.ElectronicInvoice)
                    .AsQueryable();

                if (currentBranchId.HasValue)
                {
                    salesQuery = salesQuery.Where(s => s.BranchId == currentBranchId.Value);
                }

                salesQuery = salesQuery.Where(s =>
                    (isNum && (s.Id == numVal || s.PosTicketNumber == numVal || (s.ElectronicInvoice != null && s.ElectronicInvoice.InvoiceNumber == numVal)))
                    || (s.ElectronicInvoice != null && s.ElectronicInvoice.CAE.Contains(term))
                    || (s.Customer != null && s.Customer.Name.Contains(term)));

                var saleRows = await salesQuery
                    .OrderByDescending(s => s.Date)
                    .Take(5)
                    .ToListAsync();

                foreach (var s in saleRows)
                {
                    string label = s.ElectronicInvoice != null && !string.IsNullOrWhiteSpace(s.ElectronicInvoice.CAE)
                        ? $"{s.ElectronicInvoice.InvoiceTypeDesc} {s.ElectronicInvoice.FormattedVoucherNumber}"
                        : $"Ticket #{s.FormattedTicketNumber}";
                    sales.Add(new
                    {
                        id = s.Id,
                        label,
                        customer = s.Customer?.Name ?? "Consumidor Final",
                        date = s.Date.ToString("dd/MM HH:mm"),
                        total = s.TotalAmount,
                        url = $"/Sales/Details/{s.Id}"
                    });
                }
            }

            // 4. Proveedores
            var suppliers = new List<object>();
            if (isAdmin || User.HasClaim("Permission", Permissions.Config.View))
            {
                var supRows = await _context.Suppliers
                    .AsNoTracking()
                    .Where(s => s.Name.Contains(term) || (s.TaxId != null && s.TaxId.Contains(term)))
                    .OrderBy(s => s.Name)
                    .Take(4)
                    .ToListAsync();

                foreach (var sup in supRows)
                {
                    suppliers.Add(new
                    {
                        id = sup.Id,
                        name = sup.Name,
                        taxId = sup.TaxId ?? "",
                        url = $"/Suppliers/Details/{sup.Id}"
                    });
                }
            }

            return Ok(new { products, customers, sales, suppliers });
        }
    }
}
