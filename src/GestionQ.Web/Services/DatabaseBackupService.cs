using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GestionQ.Web.Services
{
    public class BackupSettingsModel
    {
        public bool AutoEnabled { get; set; } = true;
        public int ScheduleHour { get; set; } = 3; // 03:00 AM
        public int RetentionDays { get; set; } = 14;
        public bool UploadToFtp { get; set; } = false;
        public string BackupFolder { get; set; } = "";
        public string? LastRunUtc { get; set; }
        public string? LastStatus { get; set; }
    }

    public class BackupFileInfo
    {
        public string FileName { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public DateTime CreatedAt { get; set; }
        public string SizeFormatted => SizeBytes >= 1024 * 1024
            ? $"{(SizeBytes / (1024.0 * 1024.0)):N2} MB"
            : $"{(SizeBytes / 1024.0):N1} KB";
    }

    public class BackupExecutionResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? FileName { get; set; }
        public string? CloudUrl { get; set; }
    }

    public interface IDatabaseBackupService
    {
        Task<BackupSettingsModel> GetSettingsAsync();
        Task SaveSettingsAsync(BackupSettingsModel settings);
        Task<List<BackupFileInfo>> ListBackupsAsync();
        Task<string> GetBackupFolderAsync();
        Task<BackupExecutionResult> RunBackupNowAsync(string triggeredBy = "Manual");
        Task<bool> DeleteBackupAsync(string fileName);
    }

    public class DatabaseBackupService : IDatabaseBackupService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IConfiguration _config;
        private readonly ILogger<DatabaseBackupService> _logger;

        public DatabaseBackupService(
            IServiceProvider serviceProvider,
            IConfiguration config,
            ILogger<DatabaseBackupService> logger)
        {
            _serviceProvider = serviceProvider;
            _config = config;
            _logger = logger;
        }

        private string GetDefaultBackupFolder() =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Backups");

        public async Task<BackupSettingsModel> GetSettingsAsync()
        {
            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var dict = await db.SystemSettings
                .AsNoTracking()
                .Where(s => s.Key.StartsWith("Backup_"))
                .ToDictionaryAsync(s => s.Key, s => s.Value);

            return new BackupSettingsModel
            {
                AutoEnabled = dict.GetValueOrDefault("Backup_AutoEnabled", "true") == "true",
                ScheduleHour = int.TryParse(dict.GetValueOrDefault("Backup_ScheduleHour", "3"), out int h) ? Math.Clamp(h, 0, 23) : 3,
                RetentionDays = int.TryParse(dict.GetValueOrDefault("Backup_RetentionDays", "14"), out int r) ? Math.Clamp(r, 1, 180) : 14,
                UploadToFtp = dict.GetValueOrDefault("Backup_UploadToFtp", "false") == "true",
                BackupFolder = string.IsNullOrWhiteSpace(dict.GetValueOrDefault("Backup_Folder"))
                    ? GetDefaultBackupFolder()
                    : dict["Backup_Folder"],
                LastRunUtc = dict.GetValueOrDefault("Backup_LastRun"),
                LastStatus = dict.GetValueOrDefault("Backup_LastStatus")
            };
        }

        public async Task SaveSettingsAsync(BackupSettingsModel settings)
        {
            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            await UpsertSettingAsync(db, "Backup_AutoEnabled", settings.AutoEnabled ? "true" : "false", "Backup automático habilitado");
            await UpsertSettingAsync(db, "Backup_ScheduleHour", Math.Clamp(settings.ScheduleHour, 0, 23).ToString(), "Hora del backup automático");
            await UpsertSettingAsync(db, "Backup_RetentionDays", Math.Clamp(settings.RetentionDays, 1, 180).ToString(), "Días de retención de backups");
            await UpsertSettingAsync(db, "Backup_UploadToFtp", settings.UploadToFtp ? "true" : "false", "Subir backup a FTP");
            if (!string.IsNullOrWhiteSpace(settings.BackupFolder))
            {
                await UpsertSettingAsync(db, "Backup_Folder", settings.BackupFolder.Trim(), "Carpeta local de backups");
            }

            await db.SaveChangesAsync();
        }

        public async Task<string> GetBackupFolderAsync()
        {
            var s = await GetSettingsAsync();
            string folder = string.IsNullOrWhiteSpace(s.BackupFolder) ? GetDefaultBackupFolder() : s.BackupFolder;
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            return folder;
        }

        public async Task<List<BackupFileInfo>> ListBackupsAsync()
        {
            string folder = await GetBackupFolderAsync();
            if (!Directory.Exists(folder)) return new();

            return Directory.GetFiles(folder, "*.*")
                .Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .OrderByDescending(fi => fi.CreationTime)
                .Select(fi => new BackupFileInfo
                {
                    FileName = fi.Name,
                    SizeBytes = fi.Length,
                    CreatedAt = fi.CreationTime
                })
                .ToList();
        }

        public async Task<BackupExecutionResult> RunBackupNowAsync(string triggeredBy = "Manual")
        {
            var settings = await GetSettingsAsync();
            string folder = await GetBackupFolderAsync();
            string connStr = _config.GetConnectionString("DefaultConnection") ?? "";
            var csb = new SqlConnectionStringBuilder(connStr);
            string dbName = csb.InitialCatalog;

            if (string.IsNullOrWhiteSpace(dbName))
            {
                return new BackupExecutionResult { Success = false, Message = "No se encontró el nombre de la base de datos en DefaultConnection." };
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string bakFileName = $"{dbName}_{stamp}.bak";
            string bakPath = Path.Combine(folder, bakFileName);
            string zipFileName = $"{dbName}_{stamp}.zip";
            string zipPath = Path.Combine(folder, zipFileName);

            try
            {
                using (var conn = new SqlConnection(connStr))
                {
                    await conn.OpenAsync();
                    // Intentar con COMPRESSION; si SQL Express no lo soporta, reintentar sin COMPRESSION
                    try
                    {
                        using var cmd = new SqlCommand($"BACKUP DATABASE [{dbName}] TO DISK = @p WITH FORMAT, INIT, COMPRESSION, NAME = @n", conn);
                        cmd.CommandTimeout = 300;
                        cmd.Parameters.AddWithValue("@p", bakPath);
                        cmd.Parameters.AddWithValue("@n", $"GestionQ Backup {stamp}");
                        await cmd.ExecuteNonQueryAsync();
                    }
                    catch (SqlException)
                    {
                        using var cmdFallback = new SqlCommand($"BACKUP DATABASE [{dbName}] TO DISK = @p WITH FORMAT, INIT, NAME = @n", conn);
                        cmdFallback.CommandTimeout = 300;
                        cmdFallback.Parameters.AddWithValue("@p", bakPath);
                        cmdFallback.Parameters.AddWithValue("@n", $"GestionQ Backup {stamp}");
                        await cmdFallback.ExecuteNonQueryAsync();
                    }
                }

                // Empaquetar .bak en .zip para ahorrar espacio y facilitar descarga/FTP
                string finalFileName = bakFileName;
                if (File.Exists(bakPath))
                {
                    using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                    {
                        zip.CreateEntryFromFile(bakPath, bakFileName, CompressionLevel.Optimal);
                    }
                    File.Delete(bakPath);
                    finalFileName = zipFileName;
                }

                // Subida opcional a FTP si está habilitado
                string? cloudUrl = null;
                if (settings.UploadToFtp && File.Exists(zipPath))
                {
                    try
                    {
                        using var scope = _serviceProvider.CreateScope();
                        var cloud = scope.ServiceProvider.GetService<ICloudStorageService>();
                        if (cloud != null)
                        {
                            var bytes = await File.ReadAllBytesAsync(zipPath);
                            cloudUrl = await cloud.UploadInvoicePdfAsync(bytes, zipFileName);
                        }
                    }
                    catch (Exception ftpEx)
                    {
                        _logger.LogWarning(ftpEx, "Backup local OK, pero falló la subida FTP.");
                    }
                }

                // Retención automática
                EnforceRetention(folder, settings.RetentionDays);

                // Guardar estado y auditar
                using (var scope = _serviceProvider.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    await UpsertSettingAsync(db, "Backup_LastRun", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), "Último backup ejecutado");
                    await UpsertSettingAsync(db, "Backup_LastStatus", $"OK ({triggeredBy}): {finalFileName}", "Estado último backup");
                    db.AuditLogs.Add(new AuditLog
                    {
                        Timestamp = DateTime.Now,
                        UserName = triggeredBy,
                        Module = "Sistema",
                        Action = "BackupSQL",
                        EntityName = "Database",
                        EntityId = dbName,
                        Summary = $"Backup completado ({triggeredBy}): {finalFileName}" + (cloudUrl != null ? " + FTP OK" : ""),
                        Severity = "Info"
                    });
                    await db.SaveChangesAsync();
                }

                return new BackupExecutionResult
                {
                    Success = true,
                    FileName = finalFileName,
                    CloudUrl = cloudUrl,
                    Message = $"Backup '{finalFileName}' generado correctamente" + (cloudUrl != null ? " y subido al FTP." : ".")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al ejecutar backup de base de datos");
                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    await UpsertSettingAsync(db, "Backup_LastStatus", $"ERROR ({triggeredBy}): {ex.Message}", "Estado último backup");
                    db.AuditLogs.Add(new AuditLog
                    {
                        Timestamp = DateTime.Now,
                        UserName = triggeredBy,
                        Module = "Sistema",
                        Action = "BackupSQLError",
                        EntityName = "Database",
                        EntityId = dbName,
                        Summary = $"Error al generar backup: {ex.Message}",
                        Severity = "Critical"
                    });
                    await db.SaveChangesAsync();
                }
                catch { }

                try
                {
                    var supportQueue = _serviceProvider.GetService<ISupportIncidentQueue>();
                    supportQueue?.Enqueue(new SupportReportEnvelope
                    {
                        Type = "BackgroundError",
                        SuggestedSeverity = "High",
                        Module = "Backups",
                        Title = $"Falló el Backup SQL ({triggeredBy}): {ex.Message}",
                        RawError = ex.ToString(),
                        RouteUrl = "BackgroundService/DatabaseBackup",
                        UserName = triggeredBy
                    });
                }
                catch { }

                return new BackupExecutionResult { Success = false, Message = "Error al ejecutar backup SQL: " + ex.Message };
            }
        }

        public async Task<bool> DeleteBackupAsync(string fileName)
        {
            string safe = Path.GetFileName(fileName);
            string folder = await GetBackupFolderAsync();
            string path = Path.Combine(folder, safe);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }

        private static void EnforceRetention(string folder, int retentionDays)
        {
            try
            {
                var cutoff = DateTime.Now.AddDays(-Math.Max(1, retentionDays));
                var files = Directory.GetFiles(folder, "*.*")
                    .Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                    .Select(f => new FileInfo(f))
                    .OrderByDescending(fi => fi.CreationTime)
                    .ToList();

                // Siempre conservar al menos los últimos 3 backups aunque superen retención
                foreach (var fi in files.Skip(3))
                {
                    if (fi.CreationTime < cutoff)
                    {
                        fi.Delete();
                    }
                }
            }
            catch { }
        }

        private static async Task UpsertSettingAsync(ApplicationDbContext db, string key, string value, string desc)
        {
            var existing = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key);
            if (existing == null)
            {
                db.SystemSettings.Add(new SystemSetting { Key = key, Value = value, Description = desc });
            }
            else
            {
                existing.Value = value;
            }
        }
    }

    public class AutoBackupBackgroundService : BackgroundService
    {
        private readonly IDatabaseBackupService _backupService;
        private readonly ILogger<AutoBackupBackgroundService> _logger;
        private DateTime _lastAutoRunDate = DateTime.MinValue;

        public AutoBackupBackgroundService(
            IDatabaseBackupService backupService,
            ILogger<AutoBackupBackgroundService> logger)
        {
            _backupService = backupService;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Esperar 2 minutos al inicio para no competir con migraciones / arranque
            try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var settings = await _backupService.GetSettingsAsync();
                    var now = DateTime.Now;
                    if (settings.AutoEnabled && now.Hour == settings.ScheduleHour && _lastAutoRunDate.Date != now.Date)
                    {
                        _logger.LogInformation("Iniciando backup automático programado de SQL Server...");
                        var res = await _backupService.RunBackupNowAsync("Automático");
                        if (res.Success)
                        {
                            _lastAutoRunDate = now.Date;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error en AutoBackupBackgroundService");
                }

                try { await Task.Delay(TimeSpan.FromMinutes(20), stoppingToken); } catch { break; }
            }
        }
    }
}
