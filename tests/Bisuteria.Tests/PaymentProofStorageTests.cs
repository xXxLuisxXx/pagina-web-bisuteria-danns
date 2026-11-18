using System.Text;
using Bisuteria.Application.Services;
using Bisuteria.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

public sealed class PaymentProofStorageTests
{
    [Theory]
    [InlineData("/JavaScript (app.alert('x'))")]
    [InlineData("/J#53 (app.alert('x'))")]
    [InlineData("/J#61vaScript (app.alert('x'))")]
    [InlineData("/JS\0(app.alert('x'))")]
    [InlineData("/Type /ObjStm /Filter /FlateDecode")]
    [InlineData("/Type /Obj#53tm /Filter /FlateDecode")]
    [InlineData("/Encrypt 4 0 R")]
    public async Task RejectsActiveOrUninspectablePdfBeforeCreatingFiles(string dictionary)
    {
        var root = Path.Combine(Path.GetTempPath(), "BisuteriaAuditProofs_" + Guid.NewGuid().ToString("N"));
        var storage = CreateStorage(root);
        var bytes = Encoding.ASCII.GetBytes(($"%PDF-1.7\n{dictionary}\n%%EOF").PadRight(600));
        var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "proof", "receipt.pdf")
        { Headers = new HeaderDictionary(), ContentType = "application/pdf" };

        await Assert.ThrowsAsync<BusinessRuleException>(() => storage.SaveAsync(file));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task PreservesInspectablePdfAndAllowsPrivateRead()
    {
        var root = Path.Combine(Path.GetTempPath(), "BisuteriaAuditProofs_" + Guid.NewGuid().ToString("N"));
        var storage = CreateStorage(root);
        var bytes = Encoding.ASCII.GetBytes(("%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n%%EOF").PadRight(600));
        var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "proof", "receipt.pdf")
        { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
        var stored = await storage.SaveAsync(file);
        try
        {
            Assert.Equal("application/pdf", stored.ContentType);
            await using var stream = await storage.OpenReadAsync(stored.StorageKey);
            Assert.NotNull(stream);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
        }
        finally
        {
            await storage.DeleteAsync(stored.StorageKey);
            Directory.Delete(root);
        }
    }

    private static PaymentProofStorage CreateStorage(string root) => new(new TestEnvironment
    {
        ContentRootPath = Path.GetTempPath(),
        WebRootPath = Path.Combine(Path.GetTempPath(), "BisuteriaAuditWebRoot")
    }, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    { ["PaymentProofs:StoragePath"] = root }).Build());
}
