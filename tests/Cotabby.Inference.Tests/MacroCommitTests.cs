using Cotabby.App.Macros;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Insertion;
using Cotabby.Core.Overlay;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotabby.Inference.Tests;

public sealed class MacroCommitTests
{
    private const string Run = "/1+1";

    private static FocusedField Field(int pid) => new()
    {
        ProcessId = pid,
        ProcessName = "app",
        Text = Run,
        CaretOffset = Run.Length,
        CaretRect = default,
        FieldRect = default,
        IsSingleLine = false,
        IsSecure = false,
    };

    [Theory]
    [InlineData(42, true)]
    [InlineData(7, false)]
    public async Task AMacroIsOnlyWrittenIntoTheAppItWasTypedIn(int focusedAtCommit, bool written)
    {
        var hook = new Hook();
        var focus = new Tracker { Current = Field(42) };
        var inserter = new Inserter();
        using var macros = new MacroController(hook, focus, inserter, new Preview(), NullLogger<MacroController>.Instance);

        foreach (char c in Run) hook.Press(new KeyboardEvent { Kind = KeyKind.Character, Character = c, IsKeyDown = true, VirtualKey = 0 });
        // Focus moves after the commit key, before the field is read for the edit.
        focus.AtRefresh = Field(focusedAtCommit);
        hook.Press(new KeyboardEvent { Kind = KeyKind.Tab, Character = '\0', IsKeyDown = true, VirtualKey = KeyBinding.VkTab });

        if (written)
        {
            Assert.Equal(42, await inserter.Target.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        else
        {
            await Task.Delay(200);
            Assert.False(inserter.Target.Task.IsCompleted);
        }
    }

    private sealed class Hook : IKeyboardHook
    {
        public event EventHandler<KeyEventArgs>? KeyEvent;

        public void Press(KeyboardEvent ev) => KeyEvent?.Invoke(this, new KeyEventArgs(ev));

        public void Start() { }

        public void Stop() { }

        public IKeyHold BeginHold() => throw new NotSupportedException();

        public void Dispose() { }
    }

    private sealed class Tracker : IFocusTracker
    {
        public FocusedField? Current { get; init; }

        public FocusedField? AtRefresh { get; set; }

        public event EventHandler<FocusedField?>? FocusChanged { add { } remove { } }

        public FocusedField? Refresh(bool readHostText = false) => AtRefresh ?? Current;

        public void Start() { }

        public void Stop() { }

        public void Dispose() { }
    }

    private sealed class Inserter : ITextInserter
    {
        public TaskCompletionSource<int> Target { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> InsertAsync(FocusedField target, string text, CancellationToken ct) => ReplaceAsync(target, 0, text, ct);

        public Task<bool> ReplaceAsync(FocusedField target, int deleteCount, string text, CancellationToken ct)
        {
            Target.TrySetResult(target.ProcessId);
            return Task.FromResult(true);
        }
    }

    private sealed class Preview : IOverlayPresenter
    {
        public void Show(string text, ScreenRect anchor, OverlayStyle style = OverlayStyle.Inline, FocusedField? field = null) { }

        public void Update(string text) { }

        public string? TruncatedText => null;

        public void Hide() { }
    }
}
