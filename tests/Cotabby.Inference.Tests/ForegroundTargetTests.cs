using Cotabby.Core.Focus;
using Cotabby.Win32.Insertion;

namespace Cotabby.Inference.Tests;

public class ForegroundTargetTests
{
    private static bool Never() => throw new InvalidOperationException("The window check should not run.");

    [Fact]
    public void RecheckRequiresTheOriginalEditableFieldEvenInTheSameWindow()
    {
        var target = new FocusedField
        {
            ProcessId = 42, ProcessName = "editor", FieldId = "draft", Text = "", CaretOffset = 0,
            CaretRect = default, FieldRect = default, IsSingleLine = true, IsTextFieldRole = true, IsSecure = false,
        };
        Assert.True(ForegroundTarget.CanEdit(target, target with { Label = "Email subject" }));
        Assert.False(ForegroundTarget.CanEdit(target, null));
        Assert.False(ForegroundTarget.CanEdit(target, target with { ProcessId = 7 }));
        Assert.False(ForegroundTarget.CanEdit(target, target with { FieldId = "other" }));
        Assert.False(ForegroundTarget.CanEdit(target, target with { IsSecure = true }));
        Assert.False(ForegroundTarget.CanEdit(target, target with { AutomationId = "otp" }));
    }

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
}
