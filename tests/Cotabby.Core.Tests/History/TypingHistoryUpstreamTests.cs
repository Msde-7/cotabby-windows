using Cotabby.Core.Focus;
using Cotabby.Core.History;

namespace Cotabby.Core.Tests.History;

public sealed class TypingHistoryUpstreamTests
{
    [Theory]
    [InlineData("1Password", true)]
    [InlineData("Bitwarden.exe", true)]
    [InlineData("KeePassXC", true)]
    [InlineData("notepad", false)]
    public void PasswordManagersAreExcludedByDefault(string process, bool expected) =>
        Assert.Equal(expected, TypingHistoryDefaultExclusions.IsExcluded(process));

    [Theory]
    [InlineData("My SSN is 123-45-6789 today", "My SSN is [redacted] today")]
    [InlineData("password: hunter2 please", "password: [redacted] please")]
    [InlineData("DB_PASSWORD=\"s3cr3t!\" done", "DB_PASSWORD=[redacted] done")]
    [InlineData("Your verification code is 482913 now", "Your verification code is [redacted] now")]
    [InlineData("OTP 123 456 arrived", "OTP [redacted] arrived")]
    [InlineData("error code 404 on page", "error code 404 on page")]
    [InlineData("I forgot my password again", "I forgot my password again")]
    [InlineData("token hf_abcdefghijklmnopqrstuvwxyz123456 here", "token [redacted] here")]
    [InlineData("key glpat-abcdefghijklmnopqrstuvwx here", "key [redacted] here")]
    public void ScrubberRedactsExpandedSecretShapesAndKeepsProse(string input, string expected) =>
        Assert.Equal(expected, TypingHistoryScrubber.Scrub(input));

    [Fact]
    public void CotypistImporterRefusesTooManyRows()
    {
        var json = "[" + string.Join(",", Enumerable.Range(0, 5)
            .Select(i => $"{{\"textUpToCursor\":\"Hello world number {i} with enough text\"}}")) + "]";
        var ex = Assert.Throws<CotypistImportException>(() =>
            CotypistExportImporter.RecordsFromExport(System.Text.Encoding.UTF8.GetBytes(json), rowLimit: 3));
        Assert.Contains("rows", ex.Message);
    }

    [Fact]
    public void BuiltInModelsAllHavePinnedRevisionsAndValidSha256()
    {
        foreach (var model in Cotabby.Core.Models.ModelCatalog.All)
        {
            Assert.DoesNotContain("/resolve/main/", model.DownloadUrl, StringComparison.Ordinal);
            Assert.NotNull(model.Sha256);
            Assert.Equal(64, model.Sha256!.Length);
        }
    }
}
