using Cotabby.Core.History;

namespace Cotabby.Core.Tests.History;

public sealed class TypingHistoryScrubberTests
{
    [Fact]
    public void ProseAndShortNumbersPassThrough()
    {
        const string text = "Hi Arnaud, the POC starts on 12 October at 10:30. Kind regards, Senad";
        Assert.Equal(text, TypingHistoryScrubber.Scrub(text));
    }

    [Fact]
    public void LongAllLetterWordsAreKept()
    {
        const string turkish = "Çekoslovakyalılaştıramadıklarımızdanmışsınız diye yazdım.";
        Assert.Equal(turkish, TypingHistoryScrubber.Scrub(turkish));
    }

    [Fact]
    public void CredentialsAndTokensAreRedacted()
    {
        string text = "key sk-ant-api03-abcdefghijklmnop1234 and ghp_abcdefghijklmnopqrstuvwxyz123456 "
            + "plus token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc123";
        string scrubbed = TypingHistoryScrubber.Scrub(text);

        Assert.DoesNotContain("sk-ant", scrubbed);
        Assert.DoesNotContain("ghp_", scrubbed);
        Assert.DoesNotContain("eyJhbGci", scrubbed);
        Assert.StartsWith("key [redacted] and [redacted]", scrubbed);
    }

    [Fact]
    public void CardNumbersAreRedactedButPhoneNumbersAndDatesStay()
    {
        Assert.Equal(
            "card [redacted] exp 12/27, or [redacted]",
            TypingHistoryScrubber.Scrub("card 4111 1111 1111 1111 exp 12/27, or 5500-0000-0000-0004"));
        const string prose = "Call me on +1 415 555 0100 before 2026-10-04 17:30, order 123456789012.";
        Assert.Equal(prose, TypingHistoryScrubber.Scrub(prose));
    }

    [Fact]
    public void PrivateKeyBlocksAreRedacted()
    {
        const string text =
            "here:\n-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXk\n-----END OPENSSH PRIVATE KEY-----\nthanks";
        Assert.Equal("here:\n[redacted]\nthanks", TypingHistoryScrubber.Scrub(text));
    }

    [Fact]
    public void ACredentialSplitByTheCaretIsStillRedacted()
    {
        // Each half alone is too short to look like a key. Scrubbed apart and joined again, the
        // whole key would be stored.
        var scrubbed = TypingHistoryScrubber.Scrub(before: "my key is sk-abcdefgh", after: "ijklmnop12345678 thanks");

        Assert.Equal("my key is [redacted] thanks", scrubbed.Text);
        // A secret around the caret counts as typed.
        Assert.Equal("my key is [redacted]".Length, scrubbed.TypedLength);
    }

    [Fact]
    public void TheCaretBoundarySurvivesRedactionBeforeIt()
    {
        var scrubbed = TypingHistoryScrubber.Scrub(
            before: "token ghp_abcdefghijklmnopqrstuvwxyz123456 then ", after: "the rest");

        Assert.Equal("token [redacted] then the rest", scrubbed.Text);
        Assert.Equal("token [redacted] then ".Length, scrubbed.TypedLength);
    }

    [Fact]
    public void AKeptLongWordAroundTheCaretKeepsTheBoundaryInPlace()
    {
        var scrubbed = TypingHistoryScrubber.Scrub(before: "Donaudampfschifffahrts", after: "gesellschaft fährt");

        Assert.Equal("Donaudampfschifffahrtsgesellschaft fährt", scrubbed.Text);
        Assert.Equal("Donaudampfschifffahrts".Length, scrubbed.TypedLength);
    }

    /// <summary>Built from a prefix and filler, so no complete token appears here for secret scanners to flag.</summary>
    private static string FakeKey(string prefix, int length, string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789") =>
        prefix + string.Concat(Enumerable.Range(0, length).Select(i => alphabet[i % alphabet.Length]));

    public static TheoryData<string> VendorKeys =>
    [
        FakeKey("glpat-", 20),
        FakeKey("xapp-1-", 12),
        FakeKey("AS" + "IA", 16, "ABCDEFGHIJ0123456789"),
        FakeKey("AI" + "za", 35),
        FakeKey("hf" + "_", 34, "abcdefghijklmnopqrstuvwxyzABCDEFGH"),
        FakeKey("npm" + "_", 36, "abcdefghijklmnopqrstuvwxyzABCDEFGH"),
        FakeKey("pypi-" + "AgE", 20, "abcdefghijklmnopqrstuvwxyz"),
        FakeKey("shp" + "at_", 32, "abcdef"),
        FakeKey("sk" + "_live_", 16),
        FakeKey("rk" + "_test_", 16),
    ];

    [Theory]
    [MemberData(nameof(VendorKeys))]
    public void VendorKeysAreRedacted(string key) =>
        Assert.Equal("use [redacted] here", TypingHistoryScrubber.Scrub($"use {key} here"));

    [Theory]
    [InlineData("Call hf_hub_download before the run.")]
    [InlineData("Install pypi-server on the build box.")]
    [InlineData("The ASIAPACIFICREGIONAL office called.")]
    [InlineData("Our sk-team meets on Fridays.")]
    [InlineData("I forgot my password again, can you reset it?")]
    [InlineData("The secret is out: we ship on Monday.")]
    [InlineData("Use the tokenizer: it splits on spaces.")]
    [InlineData("mypassword: is not a label we know")]
    [InlineData("Ref 2026-10-04 and 12-345-6789 and 123-456-7890")]
    [InlineData("Order 123456 shipped today.")]
    [InlineData("The code 2024 release is out.")]
    [InlineData("Error code 404 again.")]
    [InlineData("Send it to zip code 94103.")]
    [InlineData("Promo code SAVE20 still works.")]
    [InlineData("Pin the tab and call 4821.")]
    public void LookalikesInOrdinaryWritingStay(string text) => Assert.Equal(text, TypingHistoryScrubber.Scrub(text));

    [Theory]
    [InlineData("the password: hunter2 for now", "the password: [redacted] for now")]
    [InlineData("Passwd = hunter2", "Passwd = [redacted]")]
    [InlineData("pwd:abc", "pwd:[redacted]")]
    [InlineData("DB_PASSWORD=s3cr3t ok", "DB_PASSWORD=[redacted] ok")]
    [InlineData("GITHUB_TOKEN=abc ok", "GITHUB_TOKEN=[redacted] ok")]
    // An unquoted value runs to the next whitespace, so a trailing comma goes with it.
    [InlineData("secret=x, api_key: y, apikey=z", "secret=[redacted] api_key: [redacted] apikey=[redacted]")]
    [InlineData(
        """{"client_secret": "two words", "name": "Senad"}""", """{"client_secret": [redacted], "name": "Senad"}""")]
    [InlineData("SSN 123-45-6789, thanks", "SSN [redacted], thanks")]
    [InlineData("Your OTP 123456 expires soon", "Your OTP [redacted] expires soon")]
    [InlineData("verification code is 482913.", "verification code is [redacted].")]
    [InlineData("2FA code: 123 456", "2FA code: [redacted]")]
    [InlineData("security code 123", "security code [redacted]")]
    [InlineData("one-time code 9876", "one-time code [redacted]")]
    [InlineData("code: 123456", "code: [redacted]")]
    [InlineData("PIN: 4821", "PIN: [redacted]")]
    public void LabeledSecretsLoseTheirValueButKeepTheLabel(string text, string expected) =>
        Assert.Equal(expected, TypingHistoryScrubber.Scrub(text));

    [Fact]
    public void ALabeledSecretAcrossTheCaretIsRedactedWhole()
    {
        var scrubbed = TypingHistoryScrubber.Scrub(before: "my password: hun", after: "ter2 and more");

        Assert.Equal("my password: [redacted] and more", scrubbed.Text);
        Assert.Equal("my password: [redacted]".Length, scrubbed.TypedLength);
    }

    [Fact]
    public void LongRecordsKeepTheirTail()
    {
        string text = string.Concat(Enumerable.Repeat("word ", 5_000)) + "the end";
        string scrubbed = TypingHistoryScrubber.Scrub(text);

        Assert.Equal(TypingHistoryScrubber.MaximumRecordCharacters, scrubbed.Length);
        Assert.EndsWith("the end", scrubbed);
    }
}
