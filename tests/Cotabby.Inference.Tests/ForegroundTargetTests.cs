using Cotabby.Core.Focus;
using Cotabby.Win32.Insertion;

namespace Cotabby.Inference.Tests;

public class ForegroundTargetTests
{
    private static bool Never() => throw new InvalidOperationException("The window check should not run.");

    [Fact]
    public void ForegroundProcessOfTheField_Passes()
    {
        Assert.True(ForegroundTarget.Accepts(42, 42, Never));
    }

    [Fact]
    public void AnotherProcessInFront_PassesOnlyWhenItsWindowHoldsTheField()
    {
        Assert.True(ForegroundTarget.Accepts(42, 7, () => true));
        Assert.False(ForegroundTarget.Accepts(42, 7, () => false));
    }

    [Fact]
    public void TargetWithoutAProcess_CannotBeCheckedAndPasses()
    {
        Assert.True(ForegroundTarget.Accepts(0, 7, Never));
    }

    private static FocusedField Field(int pid, bool secure = false) => new()
    {
        ProcessId = pid,
        ProcessName = "app",
        Text = "",
        CaretOffset = 0,
        CaretRect = default,
        FieldRect = default,
        IsSingleLine = true,
        IsSecure = secure,
    };

    [Fact]
    public void FocusInTheTargetsAppOrUnreadable_IsAccepted()
    {
        Assert.True(ForegroundTarget.AcceptsFocus(Field(42), Field(42)));
        Assert.True(ForegroundTarget.AcceptsFocus(Field(42), null));
        Assert.True(ForegroundTarget.AcceptsFocus(Field(0), Field(7)));
    }

    [Fact]
    public void FocusInAnotherAppOrASecureField_IsRefused()
    {
        Assert.False(ForegroundTarget.AcceptsFocus(Field(42), Field(7)));
        Assert.False(ForegroundTarget.AcceptsFocus(Field(42), Field(42, secure: true)));
    }
}
