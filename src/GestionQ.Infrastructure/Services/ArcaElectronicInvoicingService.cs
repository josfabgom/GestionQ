using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using GestionQ.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GestionQ.Infrastructure.Services
{
    public class ArcaElectronicInvoicingService : IElectronicInvoicingService
    {
        private readonly ILogger<ArcaElectronicInvoicingService> _logger;
        private readonly HttpClient _httpClient;
        
        private string _wsaaUrl;
        private string _wsfeUrl;
        
        private const string WSFE_SERVICE_NAME = "wsfe";
        
        private string _cuit; // CUIT del titular del certificado, cargado dinámicamente
        private string _certPath;
        private string _keyPath;
        private string _certPassword;

        private static string _cachedToken;
        private static string _cachedSign;
        private static string _cachedTokenKey;
        private static DateTime _tokenExpiration = DateTime.MinValue;

        // Lock por (PtoVta, CbteTipo) para evitar colisiones de FECompUltimoAutorizado + 1 en pedidos concurrentes
        private static readonly ConcurrentDictionary<(int PosNumber, int InvoiceTypeCode), SemaphoreSlim> _voucherLocks = new();

        private static ArcaCertificateStatus? _cachedCertStatus;
        private static DateTime _certStatusCacheExpiration = DateTime.MinValue;

        private static string? _padronToken;
        private static string? _padronSign;
        private static DateTime _padronTokenExpiration = DateTime.MinValue;
        private static string _padronServiceName = "ws_sr_constancia_inscripcion";

        private readonly IServiceProvider _serviceProvider;
        private readonly IConfiguration _configuration;

        public static string GetCertsFolderPath()
        {
            return Path.Combine(AppContext.BaseDirectory, "Certificados");
        }

        public ArcaElectronicInvoicingService(ILogger<ArcaElectronicInvoicingService> logger, HttpClient httpClient, IConfiguration configuration, IServiceProvider serviceProvider)
        {
            _logger = logger;
            _httpClient = httpClient;
            _configuration = configuration;
            _serviceProvider = serviceProvider;
        }

        private async Task LoadSettingsAsync()
        {
            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GestionQ.Infrastructure.Data.ApplicationDbContext>();
            var settings = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToDictionaryAsync(db.SystemSettings, x => x.Key, x => x.Value);
            
            _cuit = settings.GetValueOrDefault("Afip_Cuit", _configuration["CompanyInfo:Cuit"] ?? string.Empty);
            _certPath = settings.GetValueOrDefault("Afip_CertificatePath", "");
            _keyPath = settings.GetValueOrDefault("Afip_PrivateKeyPath", "");
            _certPassword = settings.GetValueOrDefault("Afip_CertificatePassword", "");
            
            bool isProduction = false;
            if (settings.ContainsKey("Afip_Environment"))
            {
                isProduction = settings["Afip_Environment"] == "Production";
            }
            else
            {
                bool.TryParse(_configuration["Afip:UseProduction"], out isProduction);
            }
            
            if (isProduction)
            {
                _wsaaUrl = _configuration["Afip:Production:WsaaUrl"] ?? "https://wsaa.afip.gov.ar/ws/services/LoginCms";
                _wsfeUrl = _configuration["Afip:Production:WsfeUrl"] ?? "https://servicios1.afip.gov.ar/wsfev1/service.asmx";
            }
            else
            {
                _wsaaUrl = _configuration["Afip:Homologation:WsaaUrl"] ?? "https://wsaahomo.afip.gov.ar/ws/services/LoginCms";
                _wsfeUrl = _configuration["Afip:Homologation:WsfeUrl"] ?? "https://wswhomo.afip.gov.ar/wsfev1/service.asmx";
            }
        }

        public async Task<ElectronicInvoiceResponse> RequestCAEAsync(ElectronicInvoiceRequest request)
        {
            var response = new ElectronicInvoiceResponse();
            var voucherLock = _voucherLocks.GetOrAdd((request.PointOfSaleNumber, request.InvoiceTypeCode), _ => new SemaphoreSlim(1, 1));
            await voucherLock.WaitAsync();

            try
            {
                await LoadSettingsAsync();
                await EnsureAuthenticatedAsync();

                int nextVoucherNumber = await GetLastAuthorizedVoucherAsync(request.PointOfSaleNumber, request.InvoiceTypeCode) + 1;

                string soapEnvelope = BuildFECAESolicitarEnvelope(request, nextVoucherNumber, _cachedToken, _cachedSign, _cuit);

                var httpContent = new StringContent(soapEnvelope, Encoding.UTF8, "text/xml");
                httpContent.Headers.Add("SOAPAction", "\"http://ar.gov.afip.dif.FEV1/FECAESolicitar\"");

                var httpResponse = await _httpClient.PostAsync(_wsfeUrl, httpContent);
                var responseXml = await httpResponse.Content.ReadAsStringAsync();

                if (!httpResponse.IsSuccessStatusCode)
                {
                    _logger.LogError($"AFIP Error. Status: {httpResponse.StatusCode}. Content: {responseXml}");
                    response.Success = false;
                    string soapFault = ExtractSoapFault(responseXml);
                    if (!string.IsNullOrWhiteSpace(soapFault))
                    {
                        response.Errors.Add($"ARCA WSFE: {soapFault}");
                    }
                    else
                    {
                        response.Errors.Add($"Error de conexión con ARCA. Código HTTP: {(int)httpResponse.StatusCode} ({httpResponse.StatusCode})");
                    }
                    return response;
                }

                ParseFECAESolicitarResponse(responseXml, response, nextVoucherNumber);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error request CAE");
                response.Success = false;
                response.Errors.Add($"Error interno de comunicación: {ex.Message}");
            }
            finally
            {
                voucherLock.Release();
            }

            return response;
        }

        public async Task<ArcaCertificateStatus> GetCertificateStatusAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && _cachedCertStatus != null && DateTime.Now < _certStatusCacheExpiration)
            {
                return _cachedCertStatus;
            }

            var status = new ArcaCertificateStatus();
            try
            {
                await LoadSettingsAsync();
                string effectiveCertPath = string.IsNullOrWhiteSpace(_certPath)
                    ? Path.Combine(GetCertsFolderPath(), "certificate.crt")
                    : _certPath;
                if (string.IsNullOrWhiteSpace(effectiveCertPath) || !File.Exists(effectiveCertPath))
                {
                    status.IsConfigured = false;
                }
                else
                {
                    status.IsConfigured = true;
                    status.FileName = Path.GetFileName(effectiveCertPath);
                    X509Certificate2 cert = effectiveCertPath.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
                        ? new X509Certificate2(effectiveCertPath, _certPassword ?? string.Empty, X509KeyStorageFlags.EphemeralKeySet)
                        : new X509Certificate2(effectiveCertPath);

                    using (cert)
                    {
                        status.Subject = cert.Subject;
                        status.ExpiresAt = cert.NotAfter;
                        status.DaysRemaining = (int)Math.Floor((cert.NotAfter - DateTime.Now).TotalDays);
                        status.IsExpired = DateTime.Now >= cert.NotAfter;
                        status.IsExpiringSoon = !status.IsExpired && status.DaysRemaining <= 30;
                    }
                }
            }
            catch (Exception ex)
            {
                status.IsConfigured = !string.IsNullOrWhiteSpace(_certPath) && File.Exists(_certPath);
                status.FileName = string.IsNullOrWhiteSpace(_certPath) ? string.Empty : Path.GetFileName(_certPath);
                status.ErrorMessage = $"No se pudo leer la fecha de vencimiento del certificado: {ex.Message}";
            }

            _cachedCertStatus = status;
            _certStatusCacheExpiration = DateTime.Now.AddMinutes(15);
            return status;
        }

        public async Task<string> BuildQrUrlAsync(ElectronicInvoice invoice)
        {
            if (invoice == null || string.IsNullOrWhiteSpace(invoice.CAE))
                return string.Empty;

            await LoadSettingsAsync();
            string cleanCuit = new string((_cuit ?? string.Empty).Where(char.IsDigit).ToArray());
            if (!long.TryParse(cleanCuit, out long cuitNum) || cuitNum <= 0)
                return string.Empty;

            string cleanCae = new string(invoice.CAE.Where(char.IsDigit).ToArray());
            if (!long.TryParse(cleanCae, out long caeNum) || caeNum <= 0)
                return string.Empty;

            string cleanDoc = new string((invoice.DocNumber ?? string.Empty).Where(char.IsDigit).ToArray());
            long.TryParse(cleanDoc, out long docNum);

            var payload = new
            {
                ver = 1,
                fecha = invoice.IssueDate.ToString("yyyy-MM-dd"),
                cuit = cuitNum,
                ptoVta = invoice.PointOfSaleNumber,
                tipoCmp = invoice.InvoiceTypeCode,
                nroCmp = invoice.InvoiceNumber,
                importe = Math.Round(invoice.TotalAmount, 2),
                moneda = "PES",
                ctz = 1,
                tipoDocRec = invoice.DocTypeCode,
                nroDocRec = docNum,
                tipoCodAut = "E",
                codAut = caeNum
            };

            string json = JsonSerializer.Serialize(payload);
            string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
            return $"https://www.afip.gob.ar/fe/qr/?p={base64}";
        }

        private static bool IsValidCuit(string cuit)
        {
            if (string.IsNullOrEmpty(cuit) || cuit.Length != 11 || !cuit.All(char.IsDigit)) return false;
            int[] mult = { 5, 4, 3, 2, 7, 6, 5, 4, 3, 2 };
            int sum = 0;
            for (int i = 0; i < 10; i++) sum += (cuit[i] - '0') * mult[i];
            int mod = 11 - (sum % 11);
            int expected = mod == 11 ? 0 : (mod == 10 ? 9 : mod);
            return expected == (cuit[10] - '0');
        }

        private async Task<(string Token, string Sign)> AuthenticateServiceAsync(string serviceName)
        {
            var certsFolder = GetCertsFolderPath();
            var keyPath = string.IsNullOrEmpty(_keyPath) ? Path.Combine(certsFolder, "private.key") : _keyPath;
            var crtPath = string.IsNullOrEmpty(_certPath) ? Path.Combine(certsFolder, "certificate.crt") : _certPath;

            X509Certificate2 cert;
            if (crtPath.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(crtPath)) throw new Exception($"No se encuentra el certificado: {crtPath}");
                cert = new X509Certificate2(crtPath, _certPassword ?? string.Empty, X509KeyStorageFlags.EphemeralKeySet);
            }
            else
            {
                if (!File.Exists(keyPath) || !File.Exists(crtPath))
                    throw new Exception("Faltan las credenciales criptográficas de ARCA.");
                string keyPem = await File.ReadAllTextAsync(keyPath);
                string crtPem = await File.ReadAllTextAsync(crtPath);
                cert = X509Certificate2.CreateFromPem(crtPem, keyPem);
                if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
                {
                    cert = new X509Certificate2(cert.Export(X509ContentType.Pkcs12, "temp"), "temp", X509KeyStorageFlags.EphemeralKeySet);
                }
            }

            using (cert)
            {
                DateTime genTime = DateTime.UtcNow.AddMinutes(-5);
                DateTime expTime = DateTime.UtcNow.AddHours(12);
                string uniqueId = ((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
                string traXml = $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<loginTicketRequest version=""1.0"">
  <header>
    <uniqueId>{uniqueId}</uniqueId>
    <generationTime>{genTime:s}-00:00</generationTime>
    <expirationTime>{expTime:s}-00:00</expirationTime>
  </header>
  <service>{serviceName}</service>
</loginTicketRequest>";

                var signedCms = new SignedCms(new ContentInfo(Encoding.UTF8.GetBytes(traXml)));
                signedCms.ComputeSignature(new CmsSigner(cert));
                string cmsBase64 = Convert.ToBase64String(signedCms.Encode());

                string soapLogin = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"" xmlns:wsaa=""http://wsaa.view.sua.dgi.afip.gov.ar/"">
  <soapenv:Header/>
  <soapenv:Body>
    <wsaa:loginCms><wsaa:in0>{cmsBase64}</wsaa:in0></wsaa:loginCms>
  </soapenv:Body>
</soapenv:Envelope>";

                var httpContent = new StringContent(soapLogin, Encoding.UTF8, "text/xml");
                httpContent.Headers.Add("SOAPAction", "\"\"");
                var httpResponse = await _httpClient.PostAsync(_wsaaUrl, httpContent);
                var responseXml = await httpResponse.Content.ReadAsStringAsync();

                if (!httpResponse.IsSuccessStatusCode)
                {
                    if (responseXml.Contains("notAuthorized", StringComparison.OrdinalIgnoreCase) || responseXml.Contains("no autorizado", StringComparison.OrdinalIgnoreCase))
                        throw new Exception($"El certificado no tiene habilitado el servicio '{serviceName}' en el Administrador de Relaciones de ARCA.");

                    string fault = ExtractSoapFault(responseXml);
                    if (!string.IsNullOrWhiteSpace(fault))
                        throw new Exception($"Error WSAA ({serviceName}): {fault}");

                    throw new Exception($"Error WSAA ({serviceName}): HTTP {httpResponse.StatusCode}");
                }

                var doc = XDocument.Parse(responseXml);
                var loginCmsReturn = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "loginCmsReturn")?.Value;
                if (string.IsNullOrEmpty(loginCmsReturn)) throw new Exception("WSAA no devolvió ticket de acceso válido.");

                var innerDoc = XDocument.Parse(loginCmsReturn);
                var token = innerDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "token")?.Value ?? "";
                var sign = innerDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "sign")?.Value ?? "";
                return (token, sign);
            }
        }

        public async Task<ArcaTaxpayerInfo> LookupCuitAsync(string cuit)
        {
            var result = new ArcaTaxpayerInfo();
            string cleanCuit = new string((cuit ?? string.Empty).Where(char.IsDigit).ToArray());
            result.Cuit = cleanCuit;

            if (!IsValidCuit(cleanCuit))
            {
                result.Success = false;
                result.ErrorMessage = "El CUIT ingresado no es válido (debe tener 11 dígitos y dígito verificador correcto).";
                return result;
            }

            try
            {
                await LoadSettingsAsync();
                string emitterCuit = new string((_cuit ?? string.Empty).Where(char.IsDigit).ToArray());
                if (string.IsNullOrWhiteSpace(emitterCuit))
                {
                    result.Success = false;
                    result.ErrorMessage = "No hay CUIT de empresa configurado en Configuración AFIP / ARCA.";
                    return result;
                }

                if (string.IsNullOrEmpty(_padronToken) || string.IsNullOrEmpty(_padronSign) || DateTime.Now >= _padronTokenExpiration)
                {
                    TryLoadPadronTokenFromDisk();
                }

                if (string.IsNullOrEmpty(_padronToken) || string.IsNullOrEmpty(_padronSign) || DateTime.Now >= _padronTokenExpiration)
                {
                    try
                    {
                        var auth = await AuthenticateServiceAsync("ws_sr_constancia_inscripcion");
                        _padronToken = auth.Token;
                        _padronSign = auth.Sign;
                        _padronServiceName = "ws_sr_constancia_inscripcion";
                        _padronTokenExpiration = DateTime.Now.AddHours(10);
                        SavePadronTokenToDisk();
                    }
                    catch
                    {
                        var auth = await AuthenticateServiceAsync("ws_sr_padron_a5");
                        _padronToken = auth.Token;
                        _padronSign = auth.Sign;
                        _padronServiceName = "ws_sr_padron_a5";
                        _padronTokenExpiration = DateTime.Now.AddHours(10);
                        SavePadronTokenToDisk();
                    }
                }

                bool isProd = _wsfeUrl.Contains("servicios1.afip.gov.ar", StringComparison.OrdinalIgnoreCase);
                string padronUrl = isProd
                    ? "https://aws.afip.gov.ar/sr-padron/webservices/personaServiceA5"
                    : "https://awshomo.afip.gov.ar/sr-padron/webservices/personaServiceA5";

                string soapBody = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"" xmlns:a5=""http://a5.soap.ws.server.puc.sr/"">
  <soapenv:Header/>
  <soapenv:Body>
    <a5:getPersona_v2>
      <token>{_padronToken}</token>
      <sign>{_padronSign}</sign>
      <cuitRepresentada>{emitterCuit}</cuitRepresentada>
      <idPersona>{cleanCuit}</idPersona>
    </a5:getPersona_v2>
  </soapenv:Body>
</soapenv:Envelope>";

                var content = new StringContent(soapBody, Encoding.UTF8, "text/xml");
                content.Headers.Add("SOAPAction", "\"\"");
                var httpResp = await _httpClient.PostAsync(padronUrl, content);
                var xml = await httpResp.Content.ReadAsStringAsync();

                var doc = XDocument.Parse(xml);
                var fault = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "faultstring")?.Value;
                if (!string.IsNullOrWhiteSpace(fault))
                {
                    result.Success = false;
                    result.ErrorMessage = $"ARCA Padrón: {fault}";
                    return result;
                }

                var datosGenerales = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "datosGenerales");
                if (datosGenerales == null)
                {
                    // Muchos contribuyentes en ARCA (y CUITs de prueba en Homologación) devuelven datos dentro de <errorConstancia>
                    var errorConstancia = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "errorConstancia");
                    if (errorConstancia != null)
                    {
                        string ecRazon = errorConstancia.Elements().FirstOrDefault(x => x.Name.LocalName == "razonSocial")?.Value ?? "";
                        if (string.IsNullOrWhiteSpace(ecRazon))
                        {
                            string ap = errorConstancia.Elements().FirstOrDefault(x => x.Name.LocalName == "apellido")?.Value ?? "";
                            string nom = errorConstancia.Elements().FirstOrDefault(x => x.Name.LocalName == "nombre")?.Value ?? "";
                            ecRazon = $"{ap} {nom}".Trim();
                        }

                        var ecErrors = errorConstancia.Elements()
                            .Where(x => x.Name.LocalName == "error")
                            .Select(x => x.Value)
                            .Where(v => !string.IsNullOrWhiteSpace(v))
                            .ToList();

                        if (!string.IsNullOrWhiteSpace(ecRazon))
                        {
                            result.Success = true;
                            result.Name = ecRazon;
                            result.TaxCondition = "Consumidor Final";
                            return result;
                        }

                        if (ecErrors.Any())
                        {
                            result.Success = false;
                            result.ErrorMessage = "ARCA Constancia: " + string.Join(" | ", ecErrors);
                            return result;
                        }
                    }

                    result.Success = false;
                    result.ErrorMessage = "No se encontraron datos para el CUIT consultado en ARCA.";
                    return result;
                }

                string razonSocial = datosGenerales.Elements().FirstOrDefault(x => x.Name.LocalName == "razonSocial")?.Value ?? "";
                if (string.IsNullOrWhiteSpace(razonSocial))
                {
                    string apellido = datosGenerales.Elements().FirstOrDefault(x => x.Name.LocalName == "apellido")?.Value ?? "";
                    string nombre = datosGenerales.Elements().FirstOrDefault(x => x.Name.LocalName == "nombre")?.Value ?? "";
                    razonSocial = $"{apellido} {nombre}".Trim();
                }

                var dom = datosGenerales.Elements().FirstOrDefault(x => x.Name.LocalName == "domicilioFiscal");
                string direccion = dom?.Elements().FirstOrDefault(x => x.Name.LocalName == "direccion")?.Value ?? "";
                string localidad = dom?.Elements().FirstOrDefault(x => x.Name.LocalName == "localidad")?.Value
                    ?? dom?.Elements().FirstOrDefault(x => x.Name.LocalName == "descripcionProvincia")?.Value ?? "";

                // Detectar Condición frente al IVA
                var impuestosIds = doc.Descendants()
                    .Where(x => x.Name.LocalName == "impuesto")
                    .Select(x => x.Elements().FirstOrDefault(e => e.Name.LocalName == "idImpuesto")?.Value)
                    .Where(v => !string.IsNullOrEmpty(v))
                    .ToHashSet();

                bool hasMonotributoNode = doc.Descendants().Any(x => x.Name.LocalName == "datosMonotributo");
                string taxCond = "Consumidor Final";
                if (impuestosIds.Contains("30")) taxCond = "Responsable Inscripto";
                else if (hasMonotributoNode || impuestosIds.Contains("20") || impuestosIds.Contains("5095")) taxCond = "Monotributista";
                else if (impuestosIds.Contains("32")) taxCond = "Exento";

                result.Success = true;
                result.Name = razonSocial;
                result.Address = direccion;
                result.Locality = localidad;
                result.TaxCondition = taxCond;
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        private void TryLoadPadronTokenFromDisk()
        {
            try
            {
                var cachePath = Path.Combine(GetCertsFolderPath(), "padron_token_cache.xml");
                if (!File.Exists(cachePath)) return;
                var doc = XDocument.Load(cachePath);
                var expStr = doc.Root?.Element("Expiration")?.Value;
                var envStr = doc.Root?.Element("WsaaUrl")?.Value;
                if (string.Equals(envStr, _wsaaUrl, StringComparison.OrdinalIgnoreCase) &&
                    DateTime.TryParse(expStr, out var exp) && exp > DateTime.Now.AddMinutes(5))
                {
                    _padronToken = doc.Root?.Element("Token")?.Value;
                    _padronSign = doc.Root?.Element("Sign")?.Value;
                    _padronServiceName = doc.Root?.Element("Service")?.Value ?? "ws_sr_constancia_inscripcion";
                    _padronTokenExpiration = exp;
                }
            }
            catch
            {
                // Ignorar caché corrupta
            }
        }

        private void SavePadronTokenToDisk()
        {
            try
            {
                var certsDir = GetCertsFolderPath();
                if (!Directory.Exists(certsDir)) Directory.CreateDirectory(certsDir);
                var cachePath = Path.Combine(certsDir, "padron_token_cache.xml");
                var doc = new XDocument(new XElement("PadronTokenCache",
                    new XElement("Token", _padronToken ?? ""),
                    new XElement("Sign", _padronSign ?? ""),
                    new XElement("Service", _padronServiceName ?? ""),
                    new XElement("WsaaUrl", _wsaaUrl ?? ""),
                    new XElement("Expiration", _padronTokenExpiration.ToString("O"))));
                doc.Save(cachePath);
            }
            catch
            {
                // No fallar si no se puede escribir caché
            }
        }

        public async Task<int> GetLastAuthorizedVoucherAsync(int posNumber, int voucherTypeCode)
        {
            await LoadSettingsAsync();
            await EnsureAuthenticatedAsync();

            string soapEnvelope = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"" xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <FECompUltimoAutorizado xmlns=""http://ar.gov.afip.dif.FEV1/"">
      <Auth>
        <Token>{_cachedToken}</Token>
        <Sign>{_cachedSign}</Sign>
        <Cuit>{_cuit}</Cuit>
      </Auth>
      <PtoVta>{posNumber}</PtoVta>
      <CbteTipo>{voucherTypeCode}</CbteTipo>
    </FECompUltimoAutorizado>
  </soap:Body>
</soap:Envelope>";

            var httpContent = new StringContent(soapEnvelope, Encoding.UTF8, "text/xml");
            httpContent.Headers.Add("SOAPAction", "\"http://ar.gov.afip.dif.FEV1/FECompUltimoAutorizado\"");

            var httpResponse = await _httpClient.PostAsync(_wsfeUrl, httpContent);
            var responseXml = await httpResponse.Content.ReadAsStringAsync();

            if (!httpResponse.IsSuccessStatusCode)
            {
                string soapFault = ExtractSoapFault(responseXml);
                if (!string.IsNullOrWhiteSpace(soapFault))
                {
                    throw new Exception($"ARCA FECompUltimoAutorizado: {soapFault}");
                }
                throw new Exception($"AFIP Error FECompUltimoAutorizado. HTTP {(int)httpResponse.StatusCode} ({httpResponse.StatusCode}): {responseXml}");
            }

            var doc = XDocument.Parse(responseXml);
            XNamespace ns = "http://ar.gov.afip.dif.FEV1/";
            
            var result = doc.Descendants(ns + "FECompUltimoAutorizadoResult").FirstOrDefault();
            if (result != null)
            {
                var errors = result.Element(ns + "Errors");
                if (errors != null)
                {
                    var firstErr = errors.Elements(ns + "Err").FirstOrDefault();
                    if (firstErr != null)
                    {
                        var msg = firstErr.Element(ns + "Msg")?.Value;
                        if (msg != null && msg.Contains("El punto de venta no se encuentra habilitado a usar en el presente WS"))
                        {
                            msg = "El Punto de Venta configurado en el sistema no está habilitado en AFIP para Facturación Electrónica (Web Services). Debe ingresar a la web de AFIP, dar de alta un nuevo Punto de Venta para Web Services y configurarlo en el sistema.";
                        }
                        throw new Exception($"AFIP Error: {msg}");
                    }
                }
                
                var cbteNro = result.Element(ns + "CbteNro")?.Value;
                if (int.TryParse(cbteNro, out int lastNro))
                {
                    return lastNro;
                }
            }

            return 0; // If no vouchers exist yet
        }

        public async Task<bool> CheckInfrastructureStatusAsync()
        {
            try
            {
                await LoadSettingsAsync();
                
                string soapEnvelope = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"" xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <FEDummy xmlns=""http://ar.gov.afip.dif.FEV1/"" />
  </soap:Body>
</soap:Envelope>";

                var httpContent = new StringContent(soapEnvelope, Encoding.UTF8, "text/xml");
                httpContent.Headers.Add("SOAPAction", "\"http://ar.gov.afip.dif.FEV1/FEDummy\"");

                var httpResponse = await _httpClient.PostAsync(_wsfeUrl, httpContent);
                var responseXml = await httpResponse.Content.ReadAsStringAsync();

                var doc = XDocument.Parse(responseXml);
                XNamespace ns = "http://ar.gov.afip.dif.FEV1/";
                var dummyResult = doc.Descendants(ns + "FEDummyResult").FirstOrDefault();
                
                if (dummyResult != null)
                {
                    var appServer = dummyResult.Element(ns + "AppServer")?.Value;
                    var dbServer = dummyResult.Element(ns + "DbServer")?.Value;
                    var authServer = dummyResult.Element(ns + "AuthServer")?.Value;

                    return appServer == "OK" && dbServer == "OK" && authServer == "OK";
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private async Task EnsureAuthenticatedAsync()
        {
            var certsFolder = GetCertsFolderPath();
            var tokenCachePath = Path.Combine(certsFolder, "token_cache.xml");
            string currentTokenKey = $"{_wsaaUrl}|{_cuit}";

            // 1. Check memory cache (only if same environment + CUIT)
            if (!string.IsNullOrEmpty(_cachedToken) && !string.IsNullOrEmpty(_cachedSign) && _cachedTokenKey == currentTokenKey && DateTime.Now < _tokenExpiration)
            {
                return; // Valid token
            }

            // 2. Check file cache (only if same environment + CUIT)
            if (File.Exists(tokenCachePath))
            {
                try
                {
                    var cacheDoc = XDocument.Load(tokenCachePath);
                    var expStr = cacheDoc.Root.Element("Expiration")?.Value;
                    var cachedKey = cacheDoc.Root.Element("CacheKey")?.Value;
                    if (cachedKey == currentTokenKey && DateTime.TryParse(expStr, out DateTime expDate) && DateTime.Now < expDate)
                    {
                        _cachedToken = cacheDoc.Root.Element("Token")?.Value;
                        _cachedSign = cacheDoc.Root.Element("Sign")?.Value;
                        _cachedTokenKey = currentTokenKey;
                        _tokenExpiration = expDate;
                        return; // Valid token from file
                    }
                }
                catch { /* Ignore and request new token */ }
            }

            var keyPath = string.IsNullOrEmpty(_keyPath) ? Path.Combine(certsFolder, "private.key") : _keyPath;
            var crtPath = string.IsNullOrEmpty(_certPath) ? Path.Combine(certsFolder, "certificate.crt") : _certPath;

            X509Certificate2 cert;
            try
            {
                if (crtPath.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(crtPath)) throw new Exception($"No se encuentra el archivo: {crtPath}");
                    cert = new X509Certificate2(crtPath, _certPassword, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
                }
                else
                {
                    if (!File.Exists(keyPath) || !File.Exists(crtPath))
                    {
                        throw new Exception("Faltan las credenciales criptográficas (private.key o certificate.crt/pfx) para autenticarse en ARCA.");
                    }
                    string keyPem = await File.ReadAllTextAsync(keyPath);
                    string crtPem = await File.ReadAllTextAsync(crtPath);
                    cert = X509Certificate2.CreateFromPem(crtPem, keyPem);
                    
                    if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
                    {
                        cert = new X509Certificate2(cert.Export(X509ContentType.Pkcs12, "temp"), "temp", X509KeyStorageFlags.EphemeralKeySet);
                    }
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"Error al leer el certificado: {ex.Message}");
            }

            // 2. Generate LoginTicketRequest XML
            DateTime genTime = DateTime.UtcNow.AddMinutes(-5); // AFIP time tolerance
            DateTime expTime = DateTime.UtcNow.AddHours(12);

            string uniqueId = ((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
            string traXml = $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<loginTicketRequest version=""1.0"">
  <header>
    <uniqueId>{uniqueId}</uniqueId>
    <generationTime>{genTime:s}-00:00</generationTime>
    <expirationTime>{expTime:s}-00:00</expirationTime>
  </header>
  <service>{WSFE_SERVICE_NAME}</service>
</loginTicketRequest>";

            // 3. Sign TRA with CMS
            byte[] traBytes = Encoding.UTF8.GetBytes(traXml);
            var contentInfo = new ContentInfo(traBytes);
            var signedCms = new SignedCms(contentInfo);
            var cmsSigner = new CmsSigner(cert);
            
            signedCms.ComputeSignature(cmsSigner);
            byte[] cmsSignature = signedCms.Encode();
            string cmsBase64 = Convert.ToBase64String(cmsSignature);

            // 4. Send to WSAA
            string soapLogin = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"" xmlns:wsaa=""http://wsaa.view.sua.dgi.afip.gov.ar/"">
  <soapenv:Header/>
  <soapenv:Body>
    <wsaa:loginCms>
      <wsaa:in0>{cmsBase64}</wsaa:in0>
    </wsaa:loginCms>
  </soapenv:Body>
</soapenv:Envelope>";

            var httpContent = new StringContent(soapLogin, Encoding.UTF8, "text/xml");
            httpContent.Headers.Add("SOAPAction", "\"\"");
            
            var httpResponse = await _httpClient.PostAsync(_wsaaUrl, httpContent);
            var responseXml = await httpResponse.Content.ReadAsStringAsync();

            if (!httpResponse.IsSuccessStatusCode)
            {
                string soapFault = ExtractSoapFault(responseXml);
                if (!string.IsNullOrWhiteSpace(soapFault))
                {
                    if (soapFault.Contains("alreadyAuthenticated", StringComparison.OrdinalIgnoreCase) || soapFault.Contains("ya posee un TA", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new Exception($"ARCA WSAA: {soapFault}. Espere unos minutos a que venza el ticket anterior o verifique que el servidor tenga permisos de escritura en la carpeta Certificados.");
                    }
                    throw new Exception($"ARCA WSAA: {soapFault}");
                }
                throw new Exception($"Error de Autenticación AFIP (WSAA). HTTP {(int)httpResponse.StatusCode} ({httpResponse.StatusCode}): {responseXml}");
            }

            // 5. Parse Token and Sign
            var doc = XDocument.Parse(responseXml);
            var loginCmsReturn = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "loginCmsReturn")?.Value;
            
            if (string.IsNullOrEmpty(loginCmsReturn))
                throw new Exception($"WSAA no retornó loginCmsReturn válido. XML: {responseXml}");

            var innerDoc = XDocument.Parse(loginCmsReturn);
            var token = innerDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "token")?.Value;
            var sign = innerDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "sign")?.Value;

            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(sign))
                throw new Exception("WSAA no retornó Token/Sign.");

            _cachedToken = token;
            _cachedSign = sign;
            _cachedTokenKey = currentTokenKey;
            _tokenExpiration = DateTime.Now.AddHours(11); // Safe buffer

            try
            {
                Directory.CreateDirectory(certsFolder);
                var docToSave = new XDocument(
                    new XElement("Ticket",
                        new XElement("Token", token),
                        new XElement("Sign", sign),
                        new XElement("CacheKey", currentTokenKey),
                        new XElement("Expiration", _tokenExpiration.ToString("o"))
                    )
                );
                docToSave.Save(tokenCachePath);
            }
            catch { /* Ignore if cannot save */ }
        }

        private static string ExtractSoapFault(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return string.Empty;
            try
            {
                var doc = XDocument.Parse(xml);
                var faultCode = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "faultcode")?.Value?.Trim();
                var faultString = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "faultstring")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(faultString))
                {
                    return !string.IsNullOrWhiteSpace(faultCode) ? $"[{faultCode}] {faultString}" : faultString;
                }
            }
            catch { }
            return string.Empty;
        }

        private string BuildFECAESolicitarEnvelope(ElectronicInvoiceRequest req, int voucherNumber, string token, string sign, string cuit)
        {
            string fechaCbte = DateTime.Now.ToString("yyyyMMdd");

            decimal netAmount = Math.Round(req.NetAmount, 2);
            decimal vatAmount = Math.Round(req.VatAmount, 2);
            decimal exemptAmount = Math.Round(req.ExemptAmount, 2);
            decimal totalAmount = Math.Round(req.TotalAmount, 2);
            bool isTypeC = req.InvoiceTypeCode == 11 || req.InvoiceTypeCode == 12 || req.InvoiceTypeCode == 13 || req.InvoiceTypeCode == 15;

            // Para comprobantes tipo C (11, 12, 13, 15), AFIP exige ImpIVA = 0 y ImpNeto = ImpTotal (Sub Total), sin objeto IVA.
            if (isTypeC)
            {
                netAmount = totalAmount;
                vatAmount = 0;
                exemptAmount = 0;
            }

            string ivaXml = "";
            if (!isTypeC && req.VatDetails != null && req.VatDetails.Any(v => v.BaseImp > 0))
            {
                var validDetails = req.VatDetails.Where(v => v.BaseImp > 0).ToList();
                netAmount = Math.Round(validDetails.Sum(v => v.BaseImp), 2);
                vatAmount = Math.Round(validDetails.Sum(v => v.Importe), 2);
                totalAmount = Math.Round(netAmount + vatAmount + exemptAmount, 2);

                var sbIva = new StringBuilder();
                sbIva.AppendLine("\n              <Iva>");
                foreach (var vd in validDetails)
                {
                    string bStr = Math.Round(vd.BaseImp, 2).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    string iStr = Math.Round(vd.Importe, 2).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    sbIva.AppendLine("                <AlicIva>");
                    sbIva.AppendLine($"                  <Id>{vd.AfipId}</Id>");
                    sbIva.AppendLine($"                  <BaseImp>{bStr}</BaseImp>");
                    sbIva.AppendLine($"                  <Importe>{iStr}</Importe>");
                    sbIva.AppendLine("                </AlicIva>");
                }
                sbIva.Append("              </Iva>");
                ivaXml = sbIva.ToString();
            }
            else if (!isTypeC && vatAmount > 0 && netAmount > 0)
            {
                // Fallback para llamadas sin VatDetails: detectar la alícuota AFIP más cercana a (vatAmount / netAmount)
                decimal effectiveRate = (vatAmount / netAmount) * 100m;
                (int afipId, decimal stdRate)[] rates = new[]
                {
                    (5, 21.0m),
                    (4, 10.5m),
                    (6, 27.0m),
                    (8, 5.0m),
                    (9, 2.5m)
                };
                var best = rates.OrderBy(r => Math.Abs(r.stdRate - effectiveRate)).First();
                decimal taxableGross = Math.Round(netAmount + vatAmount, 2);
                netAmount = Math.Round(taxableGross / (1m + (best.stdRate / 100m)), 2);
                vatAmount = Math.Round(taxableGross - netAmount, 2);
                totalAmount = Math.Round(netAmount + vatAmount + exemptAmount, 2);

                string bStr = netAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                string iStr = vatAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                ivaXml = $@"
              <Iva>
                <AlicIva>
                  <Id>{best.afipId}</Id>
                  <BaseImp>{bStr}</BaseImp>
                  <Importe>{iStr}</Importe>
                </AlicIva>
              </Iva>";
            }

            // Format numbers to 2 decimal places for AFIP
            string netStr = netAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string vatStr = vatAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string exStr = exemptAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string totalStr = totalAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

            string cleanDocNumber = new string((req.DocNumber ?? string.Empty).Where(char.IsDigit).ToArray());
            if (string.IsNullOrEmpty(cleanDocNumber)) cleanDocNumber = "0";

            string cleanEmitterCuit = new string((cuit ?? string.Empty).Where(char.IsDigit).ToArray());
            string cbtesAsocXml = "";
            if (req.AssociatedVouchers != null && req.AssociatedVouchers.Any(a => a.TypeCode > 0 && a.Number > 0))
            {
                var sbAsoc = new StringBuilder();
                sbAsoc.AppendLine("\n              <CbtesAsoc>");
                foreach (var asoc in req.AssociatedVouchers.Where(a => a.TypeCode > 0 && a.Number > 0))
                {
                    string asocCuit = new string((!string.IsNullOrWhiteSpace(asoc.Cuit) ? asoc.Cuit : cleanEmitterCuit).Where(char.IsDigit).ToArray());
                    sbAsoc.AppendLine("                <CbteAsoc>");
                    sbAsoc.AppendLine($"                  <Tipo>{asoc.TypeCode}</Tipo>");
                    sbAsoc.AppendLine($"                  <PtoVta>{asoc.PointOfSaleNumber}</PtoVta>");
                    sbAsoc.AppendLine($"                  <Nro>{asoc.Number}</Nro>");
                    if (!string.IsNullOrWhiteSpace(asocCuit))
                    {
                        sbAsoc.AppendLine($"                  <Cuit>{asocCuit}</Cuit>");
                    }
                    if (!string.IsNullOrWhiteSpace(asoc.Date))
                    {
                        sbAsoc.AppendLine($"                  <CbteFch>{asoc.Date}</CbteFch>");
                    }
                    sbAsoc.AppendLine("                </CbteAsoc>");
                }
                sbAsoc.Append("              </CbtesAsoc>");
                cbtesAsocXml = sbAsoc.ToString();
            }

            return $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"" xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <FECAESolicitar xmlns=""http://ar.gov.afip.dif.FEV1/"">
      <Auth>
        <Token>{token}</Token>
        <Sign>{sign}</Sign>
        <Cuit>{cleanEmitterCuit}</Cuit>
      </Auth>
      <FeCAEReq>
        <FeCabReq>
          <CantReg>1</CantReg>
          <PtoVta>{req.PointOfSaleNumber}</PtoVta>
          <CbteTipo>{req.InvoiceTypeCode}</CbteTipo>
        </FeCabReq>
        <FeDetReq>
          <FECAEDetRequest>
            <Concepto>{req.ConceptCode}</Concepto>
            <DocTipo>{req.DocTypeCode}</DocTipo>
            <DocNro>{cleanDocNumber}</DocNro>
            <CbteDesde>{voucherNumber}</CbteDesde>
            <CbteHasta>{voucherNumber}</CbteHasta>
            <CbteFch>{fechaCbte}</CbteFch>
            <ImpTotal>{totalStr}</ImpTotal>
            <ImpTotConc>0.00</ImpTotConc>
            <ImpNeto>{netStr}</ImpNeto>
            <ImpOpEx>{exStr}</ImpOpEx>
            <ImpTrib>0.00</ImpTrib>
            <ImpIVA>{vatStr}</ImpIVA>
            <MonId>PES</MonId>
            <MonCotiz>1.000</MonCotiz>
            {(req.CanMisMonExt ? "<CanMisMonExt>S</CanMisMonExt>" : "")}
            <CondicionIVAReceptorId>{req.CondicionIVAReceptorId}</CondicionIVAReceptorId>
            {cbtesAsocXml}
            {ivaXml}
          </FECAEDetRequest>
        </FeDetReq>
      </FeCAEReq>
    </FECAESolicitar>
  </soap:Body>
</soap:Envelope>";
        }

        private void ParseFECAESolicitarResponse(string responseXml, ElectronicInvoiceResponse response, int expectedVoucherNumber)
        {
            var doc = XDocument.Parse(responseXml);
            XNamespace ns = "http://ar.gov.afip.dif.FEV1/";
            
            var result = doc.Descendants(ns + "FECAESolicitarResult").FirstOrDefault();
            if (result == null)
            {
                response.Success = false;
                response.Errors.Add("Formato de respuesta desconocido.");
                return;
            }

            var errors = result.Element(ns + "Errors");
            if (errors != null)
            {
                foreach (var err in errors.Elements(ns + "Err"))
                {
                    string msg = err.Element(ns + "Msg")?.Value;
                    if (!string.IsNullOrEmpty(msg))
                    {
                        if (msg.Contains("El punto de venta no se encuentra habilitado a usar en el presente WS"))
                        {
                            msg = "El Punto de Venta configurado en el sistema no está habilitado en AFIP para Facturación Electrónica (Web Services). Debe ingresar a la web de AFIP, dar de alta un nuevo Punto de Venta para Web Services y configurarlo en el sistema.";
                        }
                        response.Errors.Add(msg);
                    }
                }
            }

            var feDetResp = result.Descendants(ns + "FECAEDetResponse").FirstOrDefault();
            if (feDetResp != null)
            {
                string rdo = feDetResp.Element(ns + "Resultado")?.Value; // A = Aprobado, R = Rechazado
                response.Status = rdo == "A" ? "Approved" : "Rejected";
                
                if (response.Status == "Approved")
                {
                    response.Success = true;
                    response.CAE = feDetResp.Element(ns + "CAE")?.Value;
                    
                    var vtoCae = feDetResp.Element(ns + "CAEFchVto")?.Value;
                    if (!string.IsNullOrEmpty(vtoCae) && vtoCae.Length == 8)
                    {
                        response.CAEExpirationDate = DateTime.ParseExact(vtoCae, "yyyyMMdd", null);
                    }
                    response.InvoiceNumber = expectedVoucherNumber;
                }

                var obs = feDetResp.Element(ns + "Observaciones");
                if (obs != null)
                {
                    foreach (var o in obs.Elements(ns + "Obs"))
                    {
                        string msg = o.Element(ns + "Msg")?.Value;
                        if (!string.IsNullOrEmpty(msg))
                        {
                            if (msg.Contains("El punto de venta no se encuentra habilitado a usar en el presente WS"))
                            {
                                msg = "El Punto de Venta configurado en el sistema no está habilitado en AFIP para Facturación Electrónica (Web Services). Debe ingresar a la web de AFIP, dar de alta un nuevo Punto de Venta para Web Services y configurarlo en el sistema.";
                            }
                            response.Warnings.Add(msg);
                            if (response.Status != "Approved")
                            {
                                response.Errors.Add(msg); // Treat obs as errors if rejected
                            }
                        }
                    }
                }
            }
            else
            {
                if (!response.Errors.Any())
                {
                    response.Success = false;
                    response.Errors.Add("La respuesta no contiene el detalle del comprobante.");
                }
            }
        }

        public async Task<ElectronicInvoiceDetails?> GetInvoiceDetailsAsync(int posNumber, int invoiceTypeCode, int invoiceNumber)
        {
            await LoadSettingsAsync();
            await EnsureAuthenticatedAsync();

            string soapEnvelope = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"" xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <FECompConsultar xmlns=""http://ar.gov.afip.dif.FEV1/"">
      <Auth>
        <Token>{_cachedToken}</Token>
        <Sign>{_cachedSign}</Sign>
        <Cuit>{_cuit}</Cuit>
      </Auth>
      <FeCompConsReq>
        <CbteTipo>{invoiceTypeCode}</CbteTipo>
        <CbteNro>{invoiceNumber}</CbteNro>
        <PtoVta>{posNumber}</PtoVta>
      </FeCompConsReq>
    </FECompConsultar>
  </soap:Body>
</soap:Envelope>";

            var httpContent = new StringContent(soapEnvelope, Encoding.UTF8, "text/xml");
            httpContent.Headers.Add("SOAPAction", "\"http://ar.gov.afip.dif.FEV1/FECompConsultar\"");

            var httpResponse = await _httpClient.PostAsync(_wsfeUrl, httpContent);
            var responseXml = await httpResponse.Content.ReadAsStringAsync();

            if (!httpResponse.IsSuccessStatusCode)
            {
                throw new Exception($"AFIP Error FECompConsultar. HTTP {httpResponse.StatusCode}: {responseXml}");
            }

            var doc = XDocument.Parse(responseXml);
            XNamespace ns = "http://ar.gov.afip.dif.FEV1/";
            
            var result = doc.Descendants(ns + "FECompConsultarResult").FirstOrDefault();
            if (result != null)
            {
                var errors = result.Element(ns + "Errors");
                if (errors != null)
                {
                    // Si el error es 602, significa que no existe
                    return null;
                }

                var cbte = result.Element(ns + "ResultGet");
                if (cbte != null)
                {
                    string fchVtoStr = (string)cbte.Element(ns + "FchVto");
                    DateTime caeExp = DateTime.MinValue;
                    if (!string.IsNullOrEmpty(fchVtoStr) && fchVtoStr.Length == 8)
                    {
                        caeExp = new DateTime(int.Parse(fchVtoStr.Substring(0,4)), int.Parse(fchVtoStr.Substring(4,2)), int.Parse(fchVtoStr.Substring(6,2)));
                    }

                    return new ElectronicInvoiceDetails
                    {
                        InvoiceNumber = (int)cbte.Element(ns + "CbteDesde"),
                        InvoiceTypeCode = (int)cbte.Element(ns + "CbteTipo"),
                        PointOfSaleNumber = (int)cbte.Element(ns + "PtoVta"),
                        CAE = (string)cbte.Element(ns + "CodAutorizacion"),
                        CAEExpirationDate = caeExp,
                        Status = (string)cbte.Element(ns + "Resultado"), // A = Aprobado, R = Rechazado
                        DocNumber = (string)cbte.Element(ns + "DocNro"),
                        TotalAmount = (decimal)cbte.Element(ns + "ImpTotal"),
                        NetAmount = (decimal)cbte.Element(ns + "ImpNeto"),
                        VatAmount = (decimal)cbte.Element(ns + "ImpIVA"),
                        Date = (string)cbte.Element(ns + "CbteFch")
                    };
                }
            }

            return null;
        }
    }
}
