using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Statistics.View)]
    public class CashFlowController : Controller
    {
        private readonly ICashFlowService _cashFlowService;
        private readonly IBranchContextService _branchContext;

        public CashFlowController(ICashFlowService cashFlowService, IBranchContextService branchContext)
        {
            _cashFlowService = cashFlowService;
            _branchContext = branchContext;
        }

        public async Task<IActionResult> Index(int days = 30)
        {
            var currentBranch = await _branchContext.GetCurrentBranchAsync();
            var vm = await _cashFlowService.BuildProjectionAsync(currentBranch?.Id, days);
            ViewBag.CurrentBranch = currentBranch;
            return View(vm);
        }
    }
}
