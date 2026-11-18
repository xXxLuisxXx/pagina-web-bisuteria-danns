using System.Net;
using Bisuteria.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public partial class AuditTests
{
    [Theory]
    [InlineData("BankName", "true", false)]
    [InlineData("BankName", null, false)]
    [InlineData("BankAccountType", null, false)]
    [InlineData("BankAccountNumber", null, false)]
    [InlineData("BankAccountHolder", null, false)]
    [InlineData("BankName", "false", true)]
    public async Task BankSettingsValidateEffectiveStateBeforeSaving(string clearedKey, string? postedFlag, bool valid)
    {
        var configured = new Dictionary<string, string>
        {
            ["PaymentBankTransferEnabled"] = "true",
            ["BankName"] = "Banco ficticio de auditoría",
            ["BankAccountType"] = "Cuenta ficticia",
            ["BankAccountNumber"] = "SOLO-PRUEBAS",
            ["BankAccountHolder"] = "Titular ficticio"
        };
        Dictionary<string, string> original;
        using (var scope = f.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingService>();
            original = await settings.GetAllAsync();
            await settings.SetManyAsync(configured.Select(item => (item.Key, (string?)item.Value, (string?)null)));
        }
        try
        {
            using var admin = await f.Login("Admin");
            var fields = new Dictionary<string, string> { [$"values[{clearedKey}]"] = "" };
            if (postedFlag is not null) fields["values[PaymentBankTransferEnabled]"] = postedFlag;
            var response = await AuditFactory.Post(admin, "/Admin/Settings/Save", fields, "/Admin/Settings");
            Assert.Equal(valid ? HttpStatusCode.Redirect : HttpStatusCode.OK, response.StatusCode);
            if (!valid) Assert.Contains("Completa este dato", await response.Content.ReadAsStringAsync());

            using (var scope = f.Services.CreateScope())
            {
                var saved = await scope.ServiceProvider.GetRequiredService<ISettingService>().GetAllAsync();
                var expected = new Dictionary<string, string>(configured);
                if (valid)
                {
                    expected[clearedKey] = "";
                    expected["PaymentBankTransferEnabled"] = "false";
                }
                foreach (var item in expected) Assert.Equal(item.Value, saved[item.Key]);
            }

            if (!valid)
            {
                // Una actualización parcial válida conserva el resto de los datos y el indicador activo.
                var partial = await AuditFactory.Post(admin, "/Admin/Settings/Save", new()
                { ["values[BankName]"] = "Otro banco ficticio" }, "/Admin/Settings");
                Assert.Equal(HttpStatusCode.Redirect, partial.StatusCode);
                using var scope = f.Services.CreateScope();
                var saved = await scope.ServiceProvider.GetRequiredService<ISettingService>().GetAllAsync();
                Assert.Equal("Otro banco ficticio", saved["BankName"]);
                Assert.Equal("true", saved["PaymentBankTransferEnabled"]);
                Assert.Equal(configured["BankAccountNumber"], saved["BankAccountNumber"]);
            }
        }
        finally
        {
            using var scope = f.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ISettingService>().SetManyAsync(
                configured.Keys.Select(key => (key, (string?)original.GetValueOrDefault(key, ""), (string?)null)));
        }
    }
}
