using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using GestionQ.Domain.Constants;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Config.View)]
    public class AuditLogsController : Controller
    {
        private readonly ApplicationDbContext _context;

        public AuditLogsController(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<IActionResult> Index(string? q, string? module, string? severity, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            var query = _context.AuditLogs.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(module))
                query = query.Where(a => a.Module == module);

            if (!string.IsNullOrWhiteSpace(severity))
                query = query.Where(a => a.Severity == severity);

            if (fromDate.HasValue)
                query = query.Where(a => a.Timestamp >= fromDate.Value.Date);

            if (toDate.HasValue)
                query = query.Where(a => a.Timestamp < toDate.Value.Date.AddDays(1));

            if (!string.IsNullOrWhiteSpace(q))
            {
                string term = q.Trim();
                query = query.Where(a => a.Summary.Contains(term) || a.UserName.Contains(term) || a.Action.Contains(term) || (a.Details != null && a.Details.Contains(term)));
            }

            int total = await query.CountAsync();
            var logs = await query
                .OrderByDescending(a => a.Timestamp)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.Modules = await _context.AuditLogs.AsNoTracking().Select(a => a.Module).Distinct().OrderBy(m => m).ToListAsync();
            ViewBag.SearchQuery = q ?? "";
            ViewBag.ModuleFilter = module ?? "";
            ViewBag.SeverityFilter = severity ?? "";
            ViewBag.FromDate = fromDate;
            ViewBag.ToDate = toDate;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = total };

            return View(logs);
        }

        public async Task<IActionResult> ExportExcel(DateTime? fromDate, DateTime? toDate)
        {
            var query = _context.AuditLogs.AsNoTracking().AsQueryable();
            if (fromDate.HasValue) query = query.Where(a => a.Timestamp >= fromDate.Value.Date);
            if (toDate.HasValue) query = query.Where(a => a.Timestamp < toDate.Value.Date.AddDays(1));

            var logs = await query.OrderByDescending(a => a.Timestamp).Take(2000).ToListAsync();

            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Auditoría");
            string[] headers = { "Fecha/Hora", "Usuario", "Módulo", "Acción", "Severidad", "Resumen", "Detalle", "IP" };
            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
                cell.Style.Font.FontColor = XLColor.White;
            }

            int row = 2;
            foreach (var a in logs)
            {
                ws.Cell(row, 1).Value = a.Timestamp.ToString("dd/MM/yyyy HH:mm:ss");
                ws.Cell(row, 2).Value = a.UserName;
                ws.Cell(row, 3).Value = a.Module;
                ws.Cell(row, 4).Value = a.Action;
                ws.Cell(row, 5).Value = a.Severity;
                ws.Cell(row, 6).Value = a.Summary;
                ws.Cell(row, 7).Value = a.Details ?? "";
                ws.Cell(row, 8).Value = a.IpAddress ?? "";
                row++;
            }

            ws.Columns().AdjustToContents();
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Auditoria_GestionQ_{DateTime.Now:yyyyMMdd}.xlsx");
        }
    }
}
