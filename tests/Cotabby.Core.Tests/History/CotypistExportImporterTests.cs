using System.Text;
using System.Text.Json;
using Cotabby.Core.History;

namespace Cotabby.Core.Tests.History;

public sealed class CotypistExportImporterTests
{
    internal static byte[] Export(params Dictionary<string, string>[] rows) => JsonSerializer.SerializeToUtf8Bytes(rows);

    [Fact]
    public void KeepsOnlyTheMostCompleteSnapshotOfEachField()
    {
        var data = Export(
            new()
            {
                ["createdAt"] = "2026-06-05 16:23:53.028", ["updatedAt"] = "2026-06-05 16:23:53.028",
                ["appBundleIdentifier"] = "com.microsoft.Outlook", ["textUpToCursor"] = "Hi Arnaud, the POC is read",
                ["domain"] = "-",
            },
            new()
            {
                ["createdAt"] = "2026-06-05 16:24:10.000", ["updatedAt"] = "2026-06-05 16:24:10.000",
                ["appBundleIdentifier"] = "com.microsoft.Outlook",
                ["textUpToCursor"] = "Hi Arnaud, the POC is ready for review.",
                ["textAfterCursor"] = " Kind regards, Senad", ["domain"] = "-",
            },
            new()
            {
                ["createdAt"] = "2026-06-06 09:00:00.000", ["appBundleIdentifier"] = "com.google.Chrome",
                ["textUpToCursor"] = "Can you summarize this incident report for me please?", ["domain"] = "claude.ai",
            });

        var records = CotypistExportImporter.RecordsFromExport(data);

        Assert.Equal(2, records.Count);
        Assert.Equal("Hi Arnaud, the POC is ready for review. Kind regards, Senad", records[0].Text);
        // Cotypist's "-" means no site.
        Assert.Null(records[0].Domain);
        Assert.Equal("claude.ai", records[1].Domain);
        Assert.All(records, record => Assert.Equal(TypingHistorySource.Imported, record.Source));
    }

    [Fact]
    public void DifferentMessagesThatOpenTheSameWayAreBothKept()
    {
        var data = Export(
            new()
            {
                ["appBundleIdentifier"] = "com.apple.mail",
                ["textUpToCursor"] =
                    "Thanks for reaching out! I'd be happy to help with your billing question about the March invoice.",
            },
            new()
            {
                ["appBundleIdentifier"] = "com.apple.mail",
                ["textUpToCursor"] =
                    "Thanks for reaching out! I'd be happy to help. Unfortunately we cannot refund annual plans after thirty days.",
            });

        Assert.Equal(2, CotypistExportImporter.RecordsFromExport(data).Count);
    }

    [Fact]
    public void AnEditedEarlierSnapshotStillCollapsesIntoTheFinalText()
    {
        const string final =
            "Hi Arnaud, the POC is ready for review. I tested it on the staging server and everything works. Let me know.";
        var data = Export(
            new()
            {
                ["appBundleIdentifier"] = "com.microsoft.Outlook",
                ["textUpToCursor"] = "Hi Arnaud, the POC is ready for review. I tested it on the stagng server and it works.",
            },
            new() { ["appBundleIdentifier"] = "com.microsoft.Outlook", ["textUpToCursor"] = final });

        Assert.Equal([final], CotypistExportImporter.RecordsFromExport(data).Select(record => record.Text));
    }

    [Fact]
    public void FragmentsAreDropped()
    {
        var data = Export(new Dictionary<string, string>
        {
            ["appBundleIdentifier"] = "net.whatsapp.WhatsApp", ["textUpToCursor"] = "ok",
        });

        Assert.Empty(CotypistExportImporter.RecordsFromExport(data));
    }

    [Fact]
    public void SecretsAreScrubbedOnImport()
    {
        var data = Export(new Dictionary<string, string>
        {
            ["appBundleIdentifier"] = "com.googlecode.iterm2",
            ["textUpToCursor"] = "export OPENAI_API_KEY=sk-proj-abcdefghijklmnopqrstuvwx1234 && run the build",
        });

        string text = CotypistExportImporter.RecordsFromExport(data).Single().Text;

        Assert.DoesNotContain("sk-proj", text);
        Assert.Contains("run the build", text);
    }

    [Fact]
    public void AnExportResavedWithAByteOrderMarkStillImports()
    {
        var data = Export(new Dictionary<string, string>
        {
            ["appBundleIdentifier"] = "com.apple.mail", ["textUpToCursor"] = "Thanks for the quick reply, see you on Monday.",
        });

        Assert.Single(CotypistExportImporter.RecordsFromExport([.. Encoding.UTF8.GetPreamble(), .. data]));
    }

    private static Dictionary<string, string> Row(string text, string app = "com.apple.mail") =>
        new() { ["appBundleIdentifier"] = app, ["textUpToCursor"] = text };

    [Fact]
    public void AFileOverTheSizeLimitIsRefused()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[1024]);

            Assert.Equal(1024, CotypistExportImporter.ReadExport(path, maximumBytes: 1024).Length);
            var error = Assert.Throws<CotypistImportException>(
                () => CotypistExportImporter.ReadExport(path, maximumBytes: 1023));
            Assert.Contains("larger than 50 MB", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AnExportWithTooManyRowsIsRefused()
    {
        var data = Export([.. Enumerable.Range(0, 3).Select(i => Row($"Message number {i} about the plan."))]);

        var error = Assert.Throws<CotypistImportException>(() => CotypistExportImporter.RecordsFromExport(data, rowLimit: 2));
        Assert.Contains("250,000 rows", error.Message);
        Assert.Equal(3, CotypistExportImporter.RecordsFromExport(data, rowLimit: 3).Count);
    }

    [Fact]
    public void AChainOfEarlySnapshotsCollapsesIntoTheLongestAndASiblingStays()
    {
        // All shorter than the grouping prefix, so each lands in its own group.
        var data = Export(
            Row("See you at the offsite"),
            Row("See you at the offsite next week"),
            Row("See you at the offsite next week, Senad"),
            Row("See you at the office tomorrow"),
            // The same text in another app is another writing context.
            Row("See you at the offsite", app: "com.tinyspeck.slackmacgap"));

        Assert.Equal(
            ["See you at the office tomorrow", "See you at the offsite", "See you at the offsite next week, Senad"],
            CotypistExportImporter.RecordsFromExport(data).Select(record => record.Text).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ThousandsOfDifferentMessagesWithOneOpeningAreAllKept()
    {
        const int count = 2_000;
        var data = Export([.. Enumerable.Range(0, count).Select(i => Row(
            $"Thanks for reaching out about your invoice. Ticket alpha{i} bravo{i} charlie{i} delta{i} echo{i} resolved."))]);

        Assert.Equal(count, CotypistExportImporter.RecordsFromExport(data).Count);
    }

    [Fact]
    public void OtherJsonIsRejected()
    {
        Assert.Throws<CotypistImportException>(
            () => CotypistExportImporter.RecordsFromExport(Encoding.UTF8.GetBytes("{\"a\":1}")));
        Assert.Throws<CotypistImportException>(
            () => CotypistExportImporter.RecordsFromExport(Encoding.UTF8.GetBytes("[{\"name\":\"x\"}]")));
    }
}
