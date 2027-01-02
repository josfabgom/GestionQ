using System.IO;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Config.View)]
    public class BackupsController : Controller
    {
        private readonly IDatabaseBackupService _backupService;

        public BackupsController(IDatabaseBackupService backupService)
        {
            _backupService = backupService;
        }

        public async Task<IActionResult> Index()
        {
            ViewBag.Settings = await _backupService.GetSettingsAsync();
            var files = await _backupService.ListBackupsAsync();
            return View(files);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Manage)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateBackup()
        {
            string user = User?.Identity?.Name ?? "Admin";
            var res = await _backupService.RunBackupNowAsync(user);
            if (res.Success) TempData["Success"] = res.Message;
            else TempData["Error"] = res.Message;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Manage)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSchedule(BackupSettingsModel settings)
        {
            await _backupService.SaveSettingsAsync(settings);
            TempData["Success"] = "Configuración de backups automáticos guardada.";
            return RedirectToAction(nameof(Index));
        }

        public async Task<IActionResult> Download(string fileName)
        {
            string safe = Path.GetFileName(fileName);
            string folder = await _backupService.GetBackupFolderAsync();
            string path = Path.Combine(folder, safe);
            if (!System.IO.File.Exists(path)) return NotFound();

            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return File(stream, "application/octet-stream", safe);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Manage)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(string fileName)
        {
            bool deleted = await _backupService.DeleteBackupAsync(fileName);
            if (deleted) TempData["Success"] = $"Backup '{fileName}' eliminado.";
            else TempData["Error"] = "No se encontró el archivo de backup.";
            return RedirectToAction(nameof(Index));
        }
    }
}
