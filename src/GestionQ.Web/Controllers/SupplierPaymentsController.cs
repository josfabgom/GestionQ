using GestionQ.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GestionQ.Web.Controllers
{
    /// <summary>
    /// Controlador legacy mantenido solo para redirigir rutas antiguas hacia PaymentReceipts (módulo unificado de Órdenes de Pago).
    /// </summary>
    [Authorize(Policy = Permissions.SupplierPayments.View)]
    public class SupplierPaymentsController : Controller
    {
        public IActionResult Index()
        {
            return RedirectToAction("Index", "PaymentReceipts");
        }

        public IActionResult Create(int? supplierId, int? purchaseId)
        {
            return RedirectToAction("Create", "PaymentReceipts", new { supplierId, purchaseId });
        }
    }
}
