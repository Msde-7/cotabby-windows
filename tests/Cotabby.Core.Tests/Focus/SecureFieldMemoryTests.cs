using Cotabby.Core.Focus;

namespace Cotabby.Core.Tests.Focus;

public sealed class SecureFieldMemoryTests
{
    private readonly SecureFieldMemory _memory = new();

    [Fact]
    public void AFieldThatTurnsSecureIsNoticed()
    {
        Assert.False(_memory.Judge("input", looksSecure: false));
        Assert.True(_memory.Judge("input", looksSecure: true));
    }

    [Fact]
    public void ARevealedPasswordStaysSecureUntilAnotherFieldIsRead()
    {
        _memory.Judge("password", looksSecure: true);

        Assert.True(_memory.Judge("password", looksSecure: false));
        Assert.False(_memory.Judge("comment", looksSecure: false));
        Assert.False(_memory.Judge("password", looksSecure: false));
    }
}
