using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Data.SqlClient;

namespace GestionQ.Installer
{
    public class InstallerLogic
    {
        private const string ServiceName = "GestionQ_Web_Service";
        private const string ServiceDisplayName = "GestionQ Web Server";
        private const string ServiceDescription = "Servidor backend central para el sistema de GestionQ.";

        public event Action<string, double>? OnProgressChanged;
        public event Action<string>? OnError;

        private void ReportProgress(string status, double percent)
        {
            OnProgressChanged?.Invoke(status, percent);
        }

        private void LogMessage(string message)
        {
            // Simple helper for logging
            Debug.WriteLine(message);
        }

        public bool IsClientOnly { get; set; } = false;

        public void RunInstall(string installDir)
        {
            try
            {
                ReportProgress("Iniciando proceso...", 10);

                if (!Directory.Exists(installDir))
                {
                    Directory.CreateDirectory(installDir);
                }

                // 1. Stop existing services/processes if any
                ReportProgress("Deteniendo servicios y procesos...", 10);
                if (!IsClientOnly)
                {
                    if (!IsClientOnly) { StopService(); }
                }

                try
                {
                    var procsToKill = new[] { "GestionQ.ServerMonitor", "GestionQ.CajaPOS", "GestionQ.Desktop", "cloudflared", "GestionQ.Web" };
                    foreach (var procName in procsToKill)
                    {
                        var processes = Process.GetProcessesByName(procName);
                        foreach (var p in processes) 
                        { 
                            p.Kill(); 
                            p.WaitForExit(2000); 
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogMessage("Advertencia al detener procesos: " + ex.Message);
                }

                // 2. Extract payload
                ReportProgress("Extrayendo archivos de la aplicaciÃ³n...", 20);
                ExtractResources(installDir, isUpdate: false);

                if (!IsClientOnly)
                {
                    // 3. Install SQL Server if needed
                    string sqlExePath = Path.Combine(installDir, "SQLEXPR_x64_ESN.exe");
                    if (!File.Exists(sqlExePath)) sqlExePath = Path.Combine(installDir, "SQLEXPR_x64_ENU.exe");
                    if (!File.Exists(sqlExePath)) sqlExePath = Path.Combine(installDir, "SQL2022-SSEI-Expr.exe");
                    if (File.Exists(sqlExePath))
                    {
                        ReportProgress("Instalando SQL Server Express (puede tardar varios minutos)...", 50);
                        try
                        {
                            RunProcess(sqlExePath, "/Q /ACTION=Install /FEATURES=SQLEngine /INSTANCENAME=SQLEXPRESS /SQLSVCACCOUNT=\"NT AUTHORITY\\Network Service\" /SQLSYSADMINACCOUNTS=\"BUILTIN\\Administrators\" /AGTSVCACCOUNT=\"NT AUTHORITY\\Network Service\" /IACCEPTSQLSERVERLICENSETERMS");
                        }
                        catch (Exception ex)
                        {
                            LogMessage("Advertencia al instalar SQL Server: " + ex.Message);
                        }
                    }

                    ReportProgress("Configurando base de datos local...", 60);
                    SetupDatabase(installDir);

                    // 4. Install Service
                    ReportProgress("Instalando Servicio de Windows...", 80);
                    InstallService(installDir);

                    // 5. Configure Firewall
                    ReportProgress("Abriendo puertos en el Firewall...", 90);
                    ConfigureFirewall();

                    // 6. Start Service
                    ReportProgress("Iniciando servicio...", 95);
                    StartService();
                }

                // 7. Create shortcuts and start Server Monitor
                ReportProgress("Creando accesos directos...", 98);
                string shortcutsScript = Path.Combine(installDir, "app", "scripts", "launcher", "crear_accesos.ps1");
                if (File.Exists(shortcutsScript))
                {
                    ReportProgress("Creando accesos directos...", 95);
                    string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{shortcutsScript}\"";
                    if (IsClientOnly)
                    {
                        args += " -ClientOnly";
                    }
                    RunProcess("powershell.exe", args);
                }
                
                LaunchApps(installDir);

                ReportProgress("Â¡InstalaciÃ³n completada!", 100);
            }
            catch (Exception ex)
            {
                OnError?.Invoke(ex.Message);
                throw;
            }
        }

        public void RunUpdate(string installDir)
        {
            try
            {
                ReportProgress("Iniciando actualizaciÃ³n...", 10);
                
                if (!IsClientOnly) { StopService(); }
                try
                {
                    var procsToKill = new[] { "GestionQ.ServerMonitor", "GestionQ.CajaPOS", "GestionQ.Desktop", "cloudflared", "GestionQ.Web" }; foreach (var procName in procsToKill) { var processes = Process.GetProcessesByName(procName);
                    foreach (var p in processes) { p.Kill(); p.WaitForExit(2000); } }
                }
                catch { }

                ReportProgress("Actualizando archivos...", 50);
                ExtractResources(installDir, isUpdate: true);

                ReportProgress("Base de datos serÃ¡ actualizada al iniciar el servicio...", 60);
                // SetupDatabase(installDir); // EF Core automaticamente migra al arrancar

                if (!IsClientOnly) { ReportProgress("Verificando Servicio de Windows...", 70); InstallService(installDir); }

                ReportProgress("Actualizando accesos directos...", 80);
                string shortcutsScript = Path.Combine(installDir, "app", "scripts", "launcher", "crear_accesos.ps1");
                if (File.Exists(shortcutsScript))
                {
                    string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{shortcutsScript}\"";
                    if (IsClientOnly)
                    {
                        args += " -ClientOnly";
                    }
                    RunProcess("powershell.exe", args);
                }

                if (!IsClientOnly) { ReportProgress("Reiniciando servicio...", 95); StartService(); }
                
                LaunchApps(installDir);

                ReportProgress("Â¡ActualizaciÃ³n completada!", 100);
            }
            catch (Exception ex)
            {
                OnError?.Invoke(ex.Message);
                throw;
            }
        }

        private void ExtractResources(string targetDir, bool isUpdate)
        {
            var assembly = Assembly.GetExecutingAssembly();

            // Extract App payload
            string payloadZip = Path.Combine(targetDir, "payload.zip");
            ExtractSingleResource(assembly, "GestionQ.Installer.Resources.payload.zip", payloadZip);

            if (File.Exists(payloadZip))
            {
                // Unzip over existing
                using (ZipArchive archive = ZipFile.OpenRead(payloadZip))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue; // It's a directory

                        string destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));

                        bool isProtectedFile =
                            entry.Name.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.Equals("appsettings.Development.json", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.Equals("update_history.json", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase);

                        if ((isUpdate || isProtectedFile) && isProtectedFile && File.Exists(destPath))
                        {
                            continue; // Never overwrite existing database or config files
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                        entry.ExtractToFile(destPath, overwrite: true);
                    }
                }
                File.Delete(payloadZip);
            }

            if (!isUpdate)
            {
                // Extract SQL Installer if exists
                ExtractSingleResource(assembly, "GestionQ.Installer.Resources.SQLEXPR_x64_ESN.exe", Path.Combine(targetDir, "SQLEXPR_x64_ESN.exe"));
                ExtractSingleResource(assembly, "GestionQ.Installer.Resources.SQLEXPR_x64_ENU.exe", Path.Combine(targetDir, "SQLEXPR_x64_ENU.exe"));
                ExtractSingleResource(assembly, "GestionQ.Installer.Resources.SQL2022-SSEI-Expr.exe", Path.Combine(targetDir, "SQL2022-SSEI-Expr.exe"));
            }
        }

        private void ExtractSingleResource(Assembly assembly, string resourceName, string destPath)
        {
            using (Stream? stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream != null)
                {
                    using (var fileStream = File.Create(destPath))
                    {
                        stream.CopyTo(fileStream);
                    }
                }
            }
        }

        private void SetupDatabase(string installDir)
        {
            string connectionString = "Server=localhost\\SQLEXPRESS;Database=master;Trusted_Connection=True;TrustServerCertificate=True;";

            // Wait for SQL Server to be ready
            bool isReady = false;
            for (int i = 0; i < 120; i++) // Try for 10 minutes
            {
                try
                {
                    using (var conn = new SqlConnection(connectionString))
                    {
                        conn.Open();
                        isReady = true;
                        break;
                    }
                }
                catch
                {
                    Thread.Sleep(5000);
                }
            }

            if (!isReady)
            {
                throw new Exception("El servidor SQL no respondio despues de la instalacion.");
            }

            using (var conn = new SqlConnection(connectionString))
            {
                conn.Open();
                
                // Dar permisos de SysAdmin al Servicio de Windows para que EF Core pueda migrar
                string grantPerms = @"
                    IF SUSER_ID('NT AUTHORITY\SYSTEM') IS NOT NULL 
                    BEGIN
                        ALTER SERVER ROLE sysadmin ADD MEMBER [NT AUTHORITY\SYSTEM];
                    END";
                using (var cmd = new SqlCommand(grantPerms, conn))
                {
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private void InstallService(string installDir)
        {
            if (!IsClientOnly) { StopService(); }
            RunProcess("sc.exe", $"delete {ServiceName}", ignoreErrors: true);
            Thread.Sleep(2000);

            string exePath = Path.Combine(installDir, "app", "GestionQ.Web.exe");
            if (!File.Exists(exePath))
            {
                throw new FileNotFoundException($"No se encontrÃ³ el ejecutable del servicio web en {exePath}");
            }

            RunProcess("sc.exe", $"create {ServiceName} binPath= \"{exePath}\" start= delayed-auto DisplayName= \"{ServiceDisplayName}\"");
            RunProcess("sc.exe", $"description {ServiceName} \"{ServiceDescription}\"");

            // Si SQL Server Express está instalado localmente, declarar dependencia para que arranque primero
            try
            {
                bool hasSqlExpress = false;
                foreach (var svc in ServiceController.GetServices())
                {
                    if (svc.ServiceName.Equals("MSSQL$SQLEXPRESS", StringComparison.OrdinalIgnoreCase))
                    {
                        hasSqlExpress = true;
                        break;
                    }
                }
                if (hasSqlExpress)
                {
                    RunProcess("sc.exe", $"config {ServiceName} depend= MSSQL$SQLEXPRESS", ignoreErrors: true);
                }
            }
            catch (Exception ex)
            {
                LogMessage("Advertencia al configurar dependencia SQL: " + ex.Message);
            }

            // Configurar recuperación automática si el servicio falla o se detiene inesperadamente
            RunProcess("sc.exe", $"failure {ServiceName} reset= 86400 actions= restart/5000/restart/15000/restart/30000", ignoreErrors: true);
            RunProcess("sc.exe", $"failureflag {ServiceName} 1", ignoreErrors: true);
        }

        private void ConfigureFirewall()
        {
            RunProcess("netsh.exe", "advfirewall firewall add rule name=\"GestionQ Web App (TCP 5144)\" dir=in action=allow protocol=TCP localport=5144", ignoreErrors: true);
        }

        private void StartService()
        {
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    if (sc.Status != ServiceControllerStatus.Running)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    }
                }
            }
            catch
            {
                RunProcess("net.exe", $"start {ServiceName}", ignoreErrors: true);
            }
        }

        private void StopService()
        {
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    if (sc.Status == ServiceControllerStatus.Running)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    }
                }
            }
            catch
            {
                RunProcess("net.exe", $"stop {ServiceName}", ignoreErrors: true);
            }
        }

                private void LaunchApps(string installDir)
        {
            if (!IsClientOnly)
            {
                string monitorPath = Path.Combine(installDir, "app", "GestionQ.ServerMonitor.exe");
                if (File.Exists(monitorPath))
                {
                    Process.Start(new ProcessStartInfo { FileName = monitorPath, UseShellExecute = true });
                }
            }
            else
            {
                string desktopPath = Path.Combine(installDir, "app_cliente", "GestionQ.Desktop.exe");
                if (File.Exists(desktopPath))
                {
                    Process.Start(new ProcessStartInfo { FileName = desktopPath, UseShellExecute = true });
                }
                string posPath = Path.Combine(installDir, "app_cajapos", "GestionQ.CajaPOS.exe");
                if (File.Exists(posPath))
                {
                    Process.Start(new ProcessStartInfo { FileName = posPath, UseShellExecute = true });
                }
            }
        }

        private void RunProcess(string fileName, string arguments, bool ignoreErrors = false)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var process = Process.Start(startInfo))
            {
                if (process == null) return;
                
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0 && !ignoreErrors)
                {
                    throw new Exception($"Comando fallÃ³ ({fileName}): {error}");
                }
            }
        }
    }
}






