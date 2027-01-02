using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Security;
using GestionQ.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using GestionQ.Domain.Services;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.WebHost.UseUrls("http://*:5144");
builder.Host.UseWindowsService();

// Add services to the container.
builder.Services.AddDataProtection();
builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddControllersWithViews();
builder.Services.AddScoped<GestionQ.Web.Services.IBranchContextService, GestionQ.Web.Services.BranchContextService>();
builder.Services.AddScoped<GestionQ.Web.Services.ISupplierAccountService, GestionQ.Web.Services.SupplierAccountService>();
builder.Services.AddScoped<GestionQ.Web.Services.ICustomerAccountService, GestionQ.Web.Services.CustomerAccountService>();
builder.Services.AddScoped<GestionQ.Web.Services.IEntityRoleService, GestionQ.Web.Services.EntityRoleService>();
builder.Services.AddScoped<GestionQ.Web.Services.ICashFlowService, GestionQ.Web.Services.CashFlowService>();
builder.Services.AddScoped<GestionQ.Web.Services.IAuditService, GestionQ.Web.Services.AuditService>();
builder.Services.AddSingleton<GestionQ.Web.Services.IDatabaseBackupService, GestionQ.Web.Services.DatabaseBackupService>();
builder.Services.AddHttpClient<GestionQ.Web.Services.IBarcodeLookupService, GestionQ.Web.Services.BarcodeLookupService>();
builder.Services.AddHttpClient<IElectronicInvoicingService, ArcaElectronicInvoicingService>();
builder.Services.AddScoped<IScaleService, KretzJDataGateService>();
builder.Services.AddHttpClient<IMercadoPagoService, MercadoPagoService>();
builder.Services.AddScoped<IEmailService, SmtpEmailService>();
builder.Services.AddScoped<IInvoicePdfGenerator, InvoicePdfGenerator>();
builder.Services.AddScoped<IInvoicePdfParserService, LocalInvoicePdfParserService>();
builder.Services.AddScoped<IStockService, StockService>();
builder.Services.AddScoped<ITransferRemitoPdfGenerator, TransferRemitoPdfGenerator>();
builder.Services.AddScoped<ICloudStorageService, FtpStorageService>();
builder.Services.AddScoped<GestionQ.Web.Services.IArcaAutomationService, GestionQ.Web.Services.ArcaAutomationService>();
builder.Services.AddHostedService<GestionQ.Web.Services.DatabaseInitializationService>();
builder.Services.AddSingleton<GestionQ.Web.Services.CloudflareTunnelService>();
builder.Services.AddSingleton<GestionQ.Web.Services.ITunnelStateService>(sp => sp.GetRequiredService<GestionQ.Web.Services.CloudflareTunnelService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<GestionQ.Web.Services.CloudflareTunnelService>());
builder.Services.AddHostedService<GestionQ.Web.Services.StatsSyncService>();
builder.Services.AddHostedService<GestionQ.Web.Services.ArcaRetryBackgroundService>();
builder.Services.AddHostedService<GestionQ.Web.Services.AutoBackupBackgroundService>();

// Agente IA de Soporte Técnico (Gemini + Telegram / WhatsApp)
builder.Services.AddSingleton<GestionQ.Web.Services.ISupportClientIdentityProvider, GestionQ.Web.Services.SupportClientIdentityProvider>();
builder.Services.AddScoped<GestionQ.Web.Services.ISupportSettingsService, GestionQ.Web.Services.SupportSettingsService>();
builder.Services.AddHttpClient<GestionQ.Web.Services.ISupportGeminiTriageService, GestionQ.Web.Services.SupportGeminiTriageService>();
builder.Services.AddHttpClient<GestionQ.Web.Services.ISupportWhatsAppNotifier, GestionQ.Web.Services.SupportWhatsAppNotifier>();
builder.Services.AddSingleton<GestionQ.Web.Services.ISupportIncidentQueue, GestionQ.Web.Services.SupportIncidentQueue>();
builder.Services.AddHostedService<GestionQ.Web.Services.SupportAgentBackgroundService>();

builder.Services.AddSingleton<IAuthorizationPolicyProvider, AuthorizationPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
{
    options.Password.RequireDigit = false;
    options.Password.RequiredLength = 6;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
    
    // Allow spaces and additional characters in usernames
    options.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._@+ ";
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
});

var app = builder.Build();

app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (Exception ex)
    {
        try
        {
            var logPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GestionQ_ErrorLog.txt");
            System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] ERROR: {ex.ToString()}{Environment.NewLine}");
        }
        catch { }

        try
        {
            var supportQueue = context.RequestServices.GetService<GestionQ.Web.Services.ISupportIncidentQueue>();
            if (supportQueue != null)
            {
                var idProvider = context.RequestServices.GetService<GestionQ.Web.Services.ISupportClientIdentityProvider>();
                var path = context.Request.Path.Value ?? "/";
                string module = path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Sistema";
                supportQueue.Enqueue(new GestionQ.Web.Services.SupportReportEnvelope
                {
                    Type = "AutoError",
                    SuggestedSeverity = ex is Microsoft.Data.SqlClient.SqlException ? "Critical" : "High",
                    Module = module,
                    Title = $"{ex.GetType().Name}: {ex.Message}",
                    RawError = ex.ToString(),
                    RouteUrl = $"{context.Request.Method} {path}{context.Request.QueryString}",
                    UserName = context.User?.Identity?.IsAuthenticated == true ? context.User.Identity.Name : "Anónimo",
                    ClientPcInfo = idProvider?.ResolveOriginPc(context),
                    OccurredAt = DateTime.Now
                });
            }
        }
        catch { }

        throw;
    }
});

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

var cultureInfo = new System.Globalization.CultureInfo("es-AR");
cultureInfo.NumberFormat.NumberDecimalSeparator = ".";
cultureInfo.NumberFormat.CurrencyDecimalSeparator = ".";
cultureInfo.NumberFormat.NumberGroupSeparator = ",";
cultureInfo.NumberFormat.CurrencyGroupSeparator = ",";

app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture(cultureInfo),
    SupportedCultures = new List<System.Globalization.CultureInfo> { cultureInfo },
    SupportedUICultures = new List<System.Globalization.CultureInfo> { cultureInfo }
});

app.UseForwardedHeaders(new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions
{
    ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor |
                       Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto
});
app.UseResponseCompression();
app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.UseMiddleware<GestionQ.Web.Middleware.LicenseMiddleware>();

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["Cache-Control"] = "public,max-age=604800";
    }
});

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
