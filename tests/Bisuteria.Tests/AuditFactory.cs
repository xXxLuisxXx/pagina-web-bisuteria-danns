using System.Net;
using System.Text.RegularExpressions;
using Bisuteria.Application.DTOs.Cart;
using Bisuteria.Application.DTOs.Catalog;
using Bisuteria.Application.DTOs.Common;
using Bisuteria.Application.DTOs.Orders;
using Bisuteria.Application.Interfaces;
using Bisuteria.Application.Validators;
using Bisuteria.Domain.Entities;
using Bisuteria.Domain.Enums;
using Bisuteria.Domain.Security;
using Bisuteria.Infrastructure.Data;
using Bisuteria.Infrastructure.Identity;
using Bisuteria.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Identity;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

public sealed class MailCapture : IEmailSender
{
    public bool FailNotifications { get; set; }
    public Task SendConfirmationAsync(string email, string url, CancellationToken ct = default)
        => Task.CompletedTask;
    public Task SendNotificationAsync(string email, string subject, string text, CancellationToken ct = default)
        => FailNotifications ? Task.FromException(new InvalidOperationException("Fallo simulado")) : Task.CompletedTask;
    public string? Url { get; private set; }
    public Task SendPasswordResetAsync(string email, string resetUrl, CancellationToken ct = default)
    { Url = resetUrl; return Task.CompletedTask; }
}

public sealed class AuditFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public bool ProcessEmail { get; set; } = true;
    public string DatabaseName { get; } = "BisuteriaAudit_" + Guid.NewGuid().ToString("N");
    public string ProofStoragePath { get; } = Path.Combine(Path.GetTempPath(), "BisuteriaAuditProofs_" + Guid.NewGuid().ToString("N"));
    public string TestConnection => new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(
        Environment.GetEnvironmentVariable("BISUTERIA_TEST_CONNECTION") ?? "Server=localhost;Trusted_Connection=True;TrustServerCertificate=True")
        { InitialCatalog = DatabaseName, AttachDBFilename = "" }.ConnectionString;
    // Credencial efímera exclusiva de la base temporal, distinta en cada ejecución.
    public static string Password { get; } = $"Aa1!{Guid.NewGuid():N}";
    public int ProductId { get; private set; }
    public int CategoryId { get; private set; }
    public int HiddenProductId { get; private set; }
    public int DeliveryZoneId { get; private set; }
    public MailCapture Mail { get; } = new();
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:Initialize", "false");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["Database:Initialize"] = "false",
            // El worker no debe consultar tablas antes de migrar y completar los datos ficticios.
            ["EmailOutbox:AutoProcess"] = "false",
            ["ConnectionStrings:DefaultConnection"] = TestConnection,
            ["PaymentProofs:StoragePath"] = ProofStoragePath,
            ["PublicBaseUrl"] = "https://localhost",
            ["Payments:EnabledMethods:0"] = "CashOnDelivery"
        }));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<AppDbContext>();
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseSqlServer(TestConnection, sql => sql.EnableRetryOnFailure(3)));
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Mail);
        });
    }
    public async Task InitializeAsync()
    {
        // Todas las escrituras se realizan en esta base temporal, nunca en BisuteriaDb.
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(DatabaseName, db.Database.GetDbConnection().Database);
        Assert.Matches("^BisuteriaAudit_[0-9a-f]{32}$", DatabaseName);
        await db.Database.MigrateAsync();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach(var role in new[]{"Admin","Customer"})
            if (!await roles.RoleExistsAsync(role)) Assert.True((await roles.CreateAsync(new IdentityRole(role))).Succeeded);
        // Admin solo existe en el fixture para conservar pruebas del panel legado;
        // no recibe concesiones automáticas en bases reales.
        db.RolePermissions.AddRange(StorePermissions.All.Select(permission => new RolePermission
        {
            RoleName = "Admin", Permission = permission
        }));
        await db.SaveChangesAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        foreach (var role in new[]{"Admin","Customer","Developer","Owner","Operator"})
        {
            if (!await roles.RoleExistsAsync(role)) continue;
            var user = new ApplicationUser { UserName=$"{role.ToLower()}@example.test", Email=$"{role.ToLower()}@example.test", FirstName=role, IsActive=true };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        }
        var category = new Category { Name="Pruebas aisladas", Slug="audit", IsActive=true };
        var product = new Product { Name="Pieza de ensayo aislada", Slug="audit-product", Price=20, Stock=100, Category=category, IsActive=true, IsCustomizable=true, IsFeatured=true };
        var hidden = new Product { Name="Oculto", Slug="audit-hidden", Price=30, Stock=5, Category=category, IsActive=false };
        db.AddRange(category, product, hidden);
        db.SiteSettings.AddRange(
            new SiteSetting { Key = "WhatsApp", Value = "+1 202 555 0100" },
            new SiteSetting { Key = "ContactEmail", Value = "store@example.test" },
            new SiteSetting { Key = "InstagramUrl", Value = "https://www.instagram.com/example/" },
            new SiteSetting { Key = "TikTokUrl", Value = "https://www.tiktok.com/@example" },
            new SiteSetting { Key = "FreeShippingThreshold", Value = "" },
            new SiteSetting { Key = "ShippingCost", Value = "0" },
            new SiteSetting { Key = "PaymentBankTransferEnabled", Value = "false" },
            new SiteSetting { Key = "BankName", Value = "" },
            new SiteSetting { Key = "BankAccountType", Value = "" },
            new SiteSetting { Key = "BankAccountNumber", Value = "" },
            new SiteSetting { Key = "BankAccountHolder", Value = "" },
            new SiteSetting { Key = "BankAccountId", Value = "" });
        await db.SaveChangesAsync();
        var zone = await db.DeliveryZones.SingleAsync(item => item.City == "Manta" && item.RequiresConfirmation);
        ProductId=product.Id; HiddenProductId=hidden.Id; CategoryId=category.Id; DeliveryZoneId=zone.Id;
        scope.ServiceProvider.GetRequiredService<IConfiguration>()["EmailOutbox:AutoProcess"] = ProcessEmail.ToString();
    }
    async Task IAsyncLifetime.DisposeAsync()
    {
        await Services.GetRequiredService<PasswordRecoveryQueue>().StopAsync(CancellationToken.None);
        using var scope=Services.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.GetDbConnection().Database == DatabaseName && DatabaseName.StartsWith("BisuteriaAudit_"))
            await db.Database.EnsureDeletedAsync();
        await base.DisposeAsync();
        if (Directory.Exists(ProofStoragePath)) Directory.Delete(ProofStoragePath, recursive: true);
    }
    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress=new Uri("https://localhost"), AllowAutoRedirect=false });
    public static async Task<string> Token(HttpClient client, string path)
    {
        var response=await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var html=await response.Content.ReadAsStringAsync();
        var match=Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "Falta token en "+path);
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }
    public static async Task<HttpResponseMessage> Post(HttpClient client,string path, Dictionary<string,string> fields,string tokenPath="/Account/Login")
    {
        if (path == "/Checkout" && !fields.ContainsKey("CheckoutToken"))
        {
            var html = await client.GetStringAsync("/Checkout");
            fields["CheckoutToken"] = Regex.Match(html, "name=\"CheckoutToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        }
        fields["__RequestVerificationToken"]=await Token(client,tokenPath);
        return await client.PostAsync(path,new FormUrlEncodedContent(fields));
    }
    public async Task<HttpClient> Login(string role)
    {
        var client=Client();
        var response=await Post(client,"/Account/Login",new(){["Email"]=$"{role.ToLower()}@example.test",["Password"]=Password});
        Assert.Equal(HttpStatusCode.Redirect,response.StatusCode);
        if (response.Headers.Location!.OriginalString.StartsWith("/Account/TwoFactor", StringComparison.Ordinal))
        {
            using var scope = Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync($"{role.ToLower()}@example.test"))!;
            var key = (await users.GetAuthenticatorKeyAsync(user))!;
            var verified = await Post(client, "/Account/TwoFactor", new()
            { ["Code"] = TestTotp.Generate(key), ["RememberClient"] = "true" }, "/Account/TwoFactor");
            Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        }
        return client;
    }
}

public sealed class TestEnvironment : IWebHostEnvironment
{
    public string ApplicationName {get;set;} = "Audit";
    public string EnvironmentName {get;set;} = "Testing";
    public string ContentRootPath {get;set;} = "";
    public string WebRootPath {get;set;} = "";
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider {get;set;} = new Microsoft.Extensions.FileProviders.NullFileProvider();
    public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider {get;set;} = new Microsoft.Extensions.FileProviders.NullFileProvider();
}
