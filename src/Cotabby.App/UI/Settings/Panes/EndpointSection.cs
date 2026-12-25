using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cotabby.App.UI.Controls;
using Cotabby.Inference.OpenAICompatible;

namespace Cotabby.App.UI.Settings.Panes;

/// <summary>
/// The rows for an OpenAI-compatible endpoint. The API key goes only to the credential
/// store. It is never written to the settings file or shown again after saving. A new server
/// address is a draft until Connect, which approves the server Cotabby may send text to.
/// </summary>
internal sealed class EndpointSection
{
    private readonly Rows _rows;
    private readonly SettingsContext _context;
    private readonly OpenAICompatibleConnectionModel _connection;
    private readonly CancellationTokenSource _closed = new();
    // Counts Connect clicks, so only the latest one acts on what its refresh found.
    private int _connectAttempt;
    // The saved address the box last showed. Any other text in the box is a draft.
    private string _shownUrl;

    private readonly StatusLine _status = new();
    private readonly TextBox _url = new TextBox { Tag = OpenAICompatibleEndpointConfiguration.DefaultBaseUrl }.Styled("Input");
    private readonly TextBlock _urlHint = Ui.Text("", "Caption");
    private readonly TextBlock _urlWarning = Ui.Text("", "Caption").Themed(TextBlock.ForegroundProperty, "OrangeBrush");
    private readonly Button _connect;
    private readonly Button _useDefault;
    private readonly ComboBox _discovered = new ComboBox { MinWidth = 44, ToolTip = "Models found on the server" }.Styled("Combo");
    private readonly PasswordBox _key = new PasswordBox { Width = 240 }.Styled("PasswordInput");
    private readonly TextBlock _keyStatus = Ui.Text("", "Caption");

    public EndpointSection(Rows rows)
    {
        _rows = rows;
        _context = rows.Context;
        _connection = new OpenAICompatibleConnectionModel(_context.Host.EndpointClient);
        _connect = Ui.Button("Connect", Connect, "AccentBtn");
        _useDefault = Ui.Button(
            "Use Ollama Default", () => _url.Text = OpenAICompatibleEndpointConfiguration.DefaultBaseUrl);
        _url.Text = _shownUrl = _context.Settings.EndpointBaseUrl;
        _url.TextChanged += (_, _) => ShowUrlState();
        _url.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _connect.IsEnabled) Connect();
        };

        _context.Closed += _closed.Cancel;
        _connection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OpenAICompatibleConnectionModel.State)) ShowConnection();
        };
        _discovered.SelectionChanged += (_, _) =>
        {
            if (_discovered.SelectedItem is string model && model != _context.Settings.EndpointModel)
            {
                _context.Change(s => s.EndpointModel = model);
            }
        };
        ShowConnection();
        ShowKeyStatus();
    }

    public SettingsCard[] Cards() =>
    [
        new SettingsCard("Connection", ServerUrl(), ApiKey()),
        new SettingsCard("Endpoint Model",
            Model(),
            _rows.Segmented("API Format",
                "Chat uses /v1/chat/completions (recommended). Text uses /v1/completions "
                + "for base models that continue a raw prompt.",
                [(true, "Chat Completions"), (false, "Text Completions")],
                s => s.EndpointUsesChatApi, (s, v) => s.EndpointUsesChatApi = v)
                .Tagged("endpoint chat completion text completion api mode request openai")),
    ];

    private SettingsRow ServerUrl()
    {
        _urlHint.Margin = _urlWarning.Margin = new Thickness(0, 8, 0, 0);
        _context.OnRefresh(() =>
        {
            // The saved address can change elsewhere, such as in a reset. A draft stays.
            bool hadDraft = HasDraft;
            _shownUrl = _context.Settings.EndpointBaseUrl;
            if (!hadDraft) _url.Text = _shownUrl;
            ShowUrlState();
        });

        DockPanel.SetDock(_connect, Dock.Right);
        _connect.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_useDefault, Dock.Right);
        var content = new StackPanel
        {
            Children =
            {
                new DockPanel { Children = { _connect, _url } },
                new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _useDefault, _status } },
                _urlHint,
                _urlWarning,
            },
        };
        return _rows.Stacked("Server URL",
            "The OpenAI-compatible server address. Cotabby adds /v1 when the address has no path; "
            + "Ollama uses http://127.0.0.1:11434 by default.", content)
            .Tagged("endpoint url host ollama localhost openai v1 connect connection status lm studio vllm");
    }

    private bool HasDraft => _url.Text.Trim() != _shownUrl.Trim();

    /// <summary>Shows what the address in the box means and what Connect would do with it.</summary>
    private void ShowUrlState()
    {
        string hint = "";
        if (TryValidate(out var configuration, out var problem))
        {
            _urlWarning.Text = configuration.PrivacyWarning ?? "";
            if (!_context.Host.EndpointApproval.Allows(configuration))
            {
                hint = new OpenAICompatibleEndpointException(
                    OpenAICompatibleEndpointError.UnapprovedServer, configuration.BaseUrl).Message;
            }
        }
        else
        {
            _urlWarning.Text = problem;
        }
        if (HasDraft) hint = "Press Connect to use this address. Until then Cotabby keeps using the saved one.";
        _urlHint.Text = hint;
        _urlHint.Visibility = Ui.Shown(hint.Length > 0);
        _urlWarning.Visibility = Ui.Shown(_urlWarning.Text.Length > 0);
        _useDefault.IsEnabled = _url.Text != OpenAICompatibleEndpointConfiguration.DefaultBaseUrl;
        _connect.Content = _connection.State is OpenAICompatibleConnectionState.Ready && hint.Length == 0 ? "Refresh" : "Connect";
    }

    private SettingsRow ApiKey()
    {
        var save = Ui.Button("Save", () => StoreKey(SaveKey));
        var clear = Ui.Button("Clear", () => StoreKey(_context.Host.EndpointCredentials.DeleteApiKey));
        var content = new StackPanel { Children = { Ui.Across(_key, save, clear), _keyStatus } };
        _keyStatus.Margin = new Thickness(0, 8, 0, 0);
        return _rows.Stacked("API Key",
            "Optional bearer token, stored encrypted for your Windows account. Ollama does not require one.", content)
            .Tagged("endpoint token bearer credential authentication password");
    }

    private SettingsRow Model()
    {
        var model = new TextBox { Tag = "Enter model identifier", Width = 220 }.Styled("Input");
        _rows.Bind(model, s => s.EndpointModel, (s, v) => s.EndpointModel = v.Trim());
        _context.OnRefresh(SelectDiscovered);
        return _rows.Labeled("Model",
            "Choose a model returned by the server or enter its identifier manually.", Ui.Across(model, _discovered))
            .Tagged("endpoint identifier ollama lm studio vllm");
    }

    /// <summary>Builds the configuration for the address in the box, or gives the user-facing problem with it.</summary>
    private bool TryValidate(
        [NotNullWhen(true)] out OpenAICompatibleEndpointConfiguration? configuration,
        [NotNullWhen(false)] out string? problem)
    {
        var settings = _context.Settings;
        try
        {
            configuration = new OpenAICompatibleEndpointConfiguration(
                settings.EndpointSettings with { BaseUrl = _url.Text });
            problem = null;
            return true;
        }
        catch (OpenAICompatibleEndpointException ex)
        {
            configuration = null;
            problem = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Approves the server in the box, saves its address and a key typed next to it, and lists the
    /// server's models. The approval is saved first, so when that fails nothing else changes.
    /// </summary>
    private async void Connect()
    {
        int attempt = ++_connectAttempt;
        if (!TryValidate(out var configuration, out var problem))
        {
            _connection.SetFailure(problem);
            return;
        }
        try
        {
            _context.Host.EndpointApproval.Approve(configuration);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            _connection.SetFailure("Could not save the confirmed server. " + ex.Message);
            return;
        }
        // Models listed by the previous server do not apply to the new one.
        if (HasDraft) _connection.Invalidate();
        _shownUrl = _url.Text = _url.Text.Trim();
        _context.Change(s => s.EndpointBaseUrl = _shownUrl);
        if (_key.Password.Length > 0 && !StoreKey(SaveKey)) return;
        try
        {
            await _connection.RefreshAsync(configuration, ReadKey(), _closed.Token);

            // A refresh cancelled by closing the window or overtaken by a later one returns
            // quietly, and its models must not pick the endpoint model.
            if (_closed.IsCancellationRequested || attempt != _connectAttempt
                || _connection.State is not OpenAICompatibleConnectionState.Ready)
            {
                return;
            }
            var current = _context.Settings.EndpointModel;
            var preferred = OpenAICompatibleModelSelectionResolver.PreferredSelection(current, _connection.Models);
            if (preferred is not null && preferred != current) _context.Change(s => s.EndpointModel = preferred);
        }
        catch (Exception ex)
        {
            _context.Host.LogError(ex, "Connecting to the endpoint failed.");
        }
    }

    private void ShowConnection()
    {
        var state = _connection.State;
        _status.Set(state is OpenAICompatibleConnectionState.Ready, state.Summary);
        _connect.IsEnabled = state is not OpenAICompatibleConnectionState.Connecting;
        ShowUrlState();
        _discovered.ItemsSource = _connection.Models.Select(model => model.Id).ToList();
        _discovered.IsEnabled = _connection.Models.Count > 0;
        SelectDiscovered();
    }

    private void SelectDiscovered() => _discovered.SelectedItem = _context.Settings.EndpointModel;

    private void SaveKey() => _context.Host.EndpointCredentials.SaveApiKey(_key.Password);

    /// <summary>Changes the stored key and shows the result. False when it could not be changed.</summary>
    private bool StoreKey(Action store)
    {
        try
        {
            store();
            _key.Clear();
            ShowKeyStatus();
            return true;
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            _keyStatus.Text = "Could not update the stored key. " + ex.Message;
            return false;
        }
    }

    private void ShowKeyStatus() => _keyStatus.Text = ReadKey() is null ? "No API key is stored." : "An API key is stored.";

    /// <summary>The stored key, or null when there is none or it cannot be decrypted.</summary>
    private string? ReadKey()
    {
        try
        {
            return _context.Host.EndpointCredentials.ReadApiKey();
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            return null;
        }
    }

    private static bool IsStorageFailure(Exception ex) =>
        ex is CryptographicException or IOException or UnauthorizedAccessException;
}
