using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using GestionQ.Domain.DTOs;
using GestionQ.Domain.Entities;

namespace GestionQ.CajaPOS
{
    public class SyncWorker
    {
        private readonly HttpClient _httpClient;
        private readonly string _serverUrl;
        private readonly SemaphoreSlim _syncLock = new(1, 1);
        private CancellationTokenSource _cts = new();
        
        public event Action OnSyncCompleted;
        public event Action<string> OnSyncError;

        public SyncWorker(string serverUrl)
        {
            _serverUrl = serverUrl.TrimEnd('/');
            _httpClient = new HttpClient();
            _httpClient.Timeout = TimeSpan.FromSeconds(30);
        }

        public void Start()
        {
            _cts = new CancellationTokenSource();
            Task.Run(async () => await RunLoopAsync(_cts.Token));
        }

        public void Stop()
        {
            _cts.Cancel();
        }

        private async Task RunLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await PerformSyncAsync();
                }
                catch (Exception ex)
                {
                    OnSyncError?.Invoke(ex.Message);
                }

                await Task.Delay(TimeSpan.FromMinutes(1), token);
            }
        }

        public string PosIdentifier = Environment.MachineName;

        public async Task PerformSyncAsync()
        {
            if (!await _syncLock.WaitAsync(0))
            {
                return; // Ya hay una sincronización en curso; evitar bloqueo de SQLite
            }

            try
            {
                await PerformSyncInternalAsync();
            }
            catch (Exception ex)
            {
                LogSyncError(ex.ToString());
                throw;
            }
            finally
            {
                _syncLock.Release();
            }
        }

        private async Task PerformSyncInternalAsync()
        {
            bool dataChanged = false;
            using var db = new LocalDbContext();
            
            // 1. PUSH
            var unsyncedSales = await db.Sales.Include(s => s.Items).Include(s => s.Payments).Where(s => !s.IsSynced).ToListAsync();
            var unsyncedMovements = await db.Movements.Where(m => !m.IsSynced).ToListAsync();
            var unsyncedCustomers = await db.Customers.Where(c => EF.Property<bool>(c, "IsSynced") == false).ToListAsync();
            var unsyncedRegisters = await db.OfflineCashRegisters.Where(r => !r.IsSynced).ToListAsync();
            var allOfflineRegisters = await db.OfflineCashRegisters.ToListAsync();

            if (unsyncedSales.Any() || unsyncedMovements.Any() || unsyncedCustomers.Any() || unsyncedRegisters.Any())
            {
                var pushRequest = new SyncPushRequest
                {
                    PosIdentifier = this.PosIdentifier,
                    OfflineCashRegisters = unsyncedRegisters.Select(r => new OfflineCashRegisterSyncDto { GlobalId = r.GlobalId, UserId = r.UserId, OpeningDate = r.OpeningDate, ClosingDate = r.ClosingDate, InitialBalance = r.InitialBalance, FinalCashBalance = r.FinalCashBalance }).ToList(),
                    NewCustomers = unsyncedCustomers.Select(c => new CustomerSyncDto { Dni = c.Dni, Name = c.Name, Email = c.Email, Phone = c.Phone, Cuit = c.Cuit }).ToList(),
                    Sales = unsyncedSales.Select(s => {
                        var customer = s.CustomerId.HasValue ? db.Customers.Find(s.CustomerId.Value) : null;
                        var offlineReg = allOfflineRegisters.FirstOrDefault(r => r.Id == s.CashRegisterId);
                        return new SaleSyncDto { GlobalId = s.GlobalId, PosTicketNumber = s.Id, Date = s.Date, TotalAmount = s.TotalAmount, SubTotal = s.SubTotal, DiscountAmount = s.DiscountAmount, PaymentDiscountAmount = s.PaymentDiscountAmount, UserId = s.UserId, CashRegisterId = offlineReg == null ? s.CashRegisterId : offlineReg.ServerCashRegisterId, OfflineCashRegisterGlobalId = offlineReg?.GlobalId, CustomerDni = !string.IsNullOrWhiteSpace(customer?.Dni) ? customer.Dni : customer?.Cuit, RequestElectronicInvoice = s.RequestElectronicInvoice, IsCancelled = s.IsCancelled, CancellationDate = s.CancellationDate, Items = s.Items.Select(i => new SaleItemSyncDto { ProductId = i.ProductId, PresentationId = i.PresentationId, Quantity = i.Quantity, UnitPrice = i.UnitPrice, DiscountAmount = i.DiscountAmount }).ToList(), Payments = s.Payments.Select(p => new SalePaymentSyncDto { PaymentMethodId = p.PaymentMethodId, Amount = p.Amount, TransactionReference = p.TransactionReference }).ToList() };
                    }).ToList(),
                    Movements = unsyncedMovements.Select(m => {
                        var offlineReg = allOfflineRegisters.FirstOrDefault(r => r.Id == m.CashRegisterId);
                        return new MovementSyncDto { GlobalId = m.GlobalId, Amount = m.Amount, Type = m.Type, Description = m.Description, Date = m.Date, CashRegisterId = offlineReg == null ? m.CashRegisterId : offlineReg.ServerCashRegisterId, OfflineCashRegisterGlobalId = offlineReg?.GlobalId };
                    }).ToList()
                };

                var pushResponse = await _httpClient.PostAsJsonAsync($"{_serverUrl}/api/sync/push", pushRequest);

                if (pushResponse.IsSuccessStatusCode)
                {
                    // No longer need to map IDs. The server uses GlobalId deterministically.
                    foreach (var s in unsyncedSales) s.IsSynced = true;
                    foreach (var m in unsyncedMovements) m.IsSynced = true;
                    foreach (var r in unsyncedRegisters) r.IsSynced = true;
                    foreach (var c in unsyncedCustomers) db.Entry(c).Property("IsSynced").CurrentValue = true;
                    await db.SaveChangesAsync();
                }
                else
                {
                    string body = await pushResponse.Content.ReadAsStringAsync();
                    throw new HttpRequestException($"Error al enviar ventas/caja al servidor (HTTP {(int)pushResponse.StatusCode}): {body}");
                }
            }

            // 2. PULL
            var lastSyncDate = await db.Products.MaxAsync(p => (DateTime?)p.LastModified);
            if (await db.Products.AnyAsync(p => p.ImageUrl == null))
            {
                lastSyncDate = null;
            }
            var pullRequest = new SyncPullRequest { 
                LastSyncDate = lastSyncDate,
                PosIdentifier = this.PosIdentifier
            };

            var pullResponse = await _httpClient.PostAsJsonAsync($"{_serverUrl}/api/sync/pull", pullRequest);

            if (pullResponse.IsSuccessStatusCode)
            {
                var result = await pullResponse.Content.ReadFromJsonAsync<SyncPullResponse>();
                if (result != null)
                {
                    if (result.CompanyInfo != null)
                    {
                        var settings = await db.SystemSettings.ToListAsync();
                        db.SystemSettings.RemoveRange(settings);
                        
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyName", Value = result.CompanyInfo.Name ?? "" });
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyFantasyName", Value = result.CompanyInfo.FantasyName ?? "" });
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyCuit", Value = result.CompanyInfo.Cuit ?? "" });
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyAddress", Value = result.CompanyInfo.Address ?? "" });
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyTaxCondition", Value = result.CompanyInfo.TaxCondition ?? "" });
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyIIBB", Value = result.CompanyInfo.IIBB ?? "" });
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyStartOfActivities", Value = result.CompanyInfo.StartOfActivities ?? "" });
                        db.SystemSettings.Add(new SystemSetting { Key = "CompanyLogoUrl", Value = result.CompanyInfo.LogoUrl ?? "" });
                        
                        if (result.CompanyInfo.DefaultPaymentMethodId.HasValue)
                        {
                            db.SystemSettings.Add(new SystemSetting { Key = "DefaultPaymentMethodId", Value = result.CompanyInfo.DefaultPaymentMethodId.Value.ToString() });
                        }

                        db.SystemSettings.Add(new SystemSetting
                        {
                            Key = "Afip_ConsumerFinalDniThreshold",
                            Value = result.CompanyInfo.ConsumerFinalDniThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        });
                        
                        if (!string.IsNullOrEmpty(result.CompanyInfo.LogoUrl))
                        {
                            await DownloadImageAsync(result.CompanyInfo.LogoUrl);
                        }
                    }

                    // Guardar el Punto de Venta asignado por el servidor (PosNumber y PosName)
                    int syncedPosNumber = result.PosNumber > 0 ? result.PosNumber : 1;
                    var existingPosNum = db.SystemSettings.Local.FirstOrDefault(s => s.Key == "PosNumber")
                        ?? await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "PosNumber");
                    if (existingPosNum == null || db.Entry(existingPosNum).State == EntityState.Deleted)
                    {
                        db.SystemSettings.Add(new SystemSetting { Key = "PosNumber", Value = syncedPosNumber.ToString() });
                    }
                    else
                    {
                        existingPosNum.Value = syncedPosNumber.ToString();
                    }

                    if (!string.IsNullOrWhiteSpace(result.PosName))
                    {
                        var existingPosName = db.SystemSettings.Local.FirstOrDefault(s => s.Key == "PosName")
                            ?? await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "PosName");
                        if (existingPosName == null || db.Entry(existingPosName).State == EntityState.Deleted)
                        {
                            db.SystemSettings.Add(new SystemSetting { Key = "PosName", Value = result.PosName });
                        }
                        else
                        {
                            existingPosName.Value = result.PosName;
                        }
                    }

                    if (result.Users != null && result.Users.Any())
                    {
                        var usersSetting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "PosUsers");
                        string usersText = System.Text.Json.JsonSerializer.Serialize(result.Users);
                        if (usersSetting == null)
                        {
                            db.SystemSettings.Add(new SystemSetting { Key = "PosUsers", Value = usersText });
                        }
                        else
                        {
                            usersSetting.Value = usersText;
                        }
                    }

                    if (result.Products.Any())
                    {
                        foreach (var pDto in result.Products)
                        {
                            var localProduct = await db.Products.FirstOrDefaultAsync(p => p.Id == pDto.Id);
                            if (localProduct == null)
                            {
                                db.Products.Add(new Product { Id = pDto.Id, InternalCode = pDto.InternalCode, Barcode = pDto.Barcode, Name = pDto.Name, Price = pDto.Price, Stock = pDto.Stock, IsActive = pDto.IsActive, LastModified = pDto.LastModified, CreationDate = DateTime.Now, ImageUrl = pDto.ImageUrl });
                            }
                            else
                            {
                                localProduct.InternalCode = pDto.InternalCode; localProduct.Barcode = pDto.Barcode; localProduct.Name = pDto.Name; localProduct.Price = pDto.Price; localProduct.Stock = pDto.Stock; localProduct.IsActive = pDto.IsActive; localProduct.LastModified = pDto.LastModified; localProduct.ImageUrl = pDto.ImageUrl;
                            }

                            if (!string.IsNullOrEmpty(pDto.ImageUrl))
                            {
                                await DownloadImageAsync(pDto.ImageUrl);
                            }
                        }
                    }
                    
                    if (result.Customers.Any())
                    {
                        // Resync simple: clear and add (offline mode cache)
                        var currentCustomers = await db.Customers.ToListAsync();
                        db.Customers.RemoveRange(currentCustomers);
                        foreach (var c in result.Customers)
                        {
                            db.Customers.Add(new Customer { Id = c.Id, Name = c.Name, Email = c.Email, Phone = c.Phone, Dni = c.Dni, Cuit = c.Cuit, IsActive = c.IsActive });
                        }
                    }

                    if (result.ProductPresentations != null)
                    {
                        var currentPres = await db.ProductPresentations.ToListAsync();
                        db.ProductPresentations.RemoveRange(currentPres);
                        foreach (var presDto in result.ProductPresentations)
                        {
                            db.ProductPresentations.Add(new ProductPresentation
                            {
                                Id = presDto.Id,
                                ProductId = presDto.ProductId,
                                Name = presDto.Name,
                                Barcode = presDto.Barcode,
                                Quantity = presDto.Quantity,
                                Price = presDto.Price,
                                ProfitMargin = presDto.ProfitMargin,
                                IsBulk = presDto.IsBulk,
                                IsActive = presDto.IsActive
                            });
                        }
                    }

                    if (result.Departments.Any())
                    {
                        var currentDepts = await db.Departments.ToListAsync();
                        db.Departments.RemoveRange(currentDepts);
                        foreach (var d in result.Departments)
                        {
                            db.Departments.Add(new Department { Id = d.Id, Name = d.Name, Hotkey = d.Hotkey, VirtualProductId = d.VirtualProductId, VatRateId = 1 });
                        }
                    }

                    if (result.PaymentMethods.Any())
                    {
                        var currentPms = await db.PaymentMethods.ToListAsync();
                        db.PaymentMethods.RemoveRange(currentPms);
                        foreach (var pm in result.PaymentMethods)
                        {
                            db.PaymentMethods.Add(new PaymentMethod { Id = pm.Id, Name = pm.Name, IsActive = pm.IsActive, DiscountPercentage = pm.DiscountPercentage, DiscountValidFrom = pm.DiscountValidFrom, DiscountValidTo = pm.DiscountValidTo });
                        }
                    }

                    if (result.ActivePromotions != null)
                    {
                        var promosSetting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "ActivePromotions");
                        string promosText = result.ActivePromotions.Any() ? System.Text.Json.JsonSerializer.Serialize(result.ActivePromotions) : "[]";
                        
                        if (promosSetting == null)
                        {
                            db.SystemSettings.Add(new SystemSetting { Key = "ActivePromotions", Value = promosText });
                        }
                        else
                        {
                            promosSetting.Value = promosText;
                        }
                    }

                    await db.SaveChangesAsync();
                    dataChanged = true;
                }
            }
            else
            {
                string body = await pullResponse.Content.ReadAsStringAsync();
                throw new HttpRequestException($"Error al descargar datos del servidor (HTTP {(int)pullResponse.StatusCode}): {body}");
            }
            
            // Notificar solo si tanto PUSH como PULL fueron exitosos
            OnSyncCompleted?.Invoke();
        }

        private static void LogSyncError(string message)
        {
            try
            {
                string logPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sync_error.log");
                System.IO.File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch
            {
                try
                {
                    string fallbackDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionQ");
                    System.IO.Directory.CreateDirectory(fallbackDir);
                    string fallbackPath = System.IO.Path.Combine(fallbackDir, "sync_error.log");
                    System.IO.File.AppendAllText(fallbackPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
                }
                catch { }
            }
        }

        private async Task DownloadImageAsync(string relativeUrl)
        {
            try
            {
                string localPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relativeUrl.TrimStart('/'));
                string directory = System.IO.Path.GetDirectoryName(localPath);
                if (directory != null && !System.IO.Directory.Exists(directory))
                {
                    System.IO.Directory.CreateDirectory(directory);
                }

                bool isLogo = relativeUrl.Contains("logo.png");
                if (isLogo || !System.IO.File.Exists(localPath))
                {
                    var fullUrl = $"{_serverUrl}/{relativeUrl.TrimStart('/')}";
                    var imageBytes = await _httpClient.GetByteArrayAsync(fullUrl);
                    await System.IO.File.WriteAllBytesAsync(localPath, imageBytes);
                }
            }
            catch
            {
                // Ignore download errors to not break sync
            }
        }
    }
}



