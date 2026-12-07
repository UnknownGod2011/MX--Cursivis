using System.IO;
using System.Text.Json;
using Cursivis.Companion.LiveMode;
using Cursivis.Security;
using Xunit;

namespace Cursivis.Companion.Tests;

public sealed class MarketplaceReviewTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("Cursivis review ").FullName;
    private readonly LiveModeSettingsService _settings;
    private readonly LiveModeActionHistoryService _history;
    private readonly LiveModeAutomationService _tools;
    private int _settingsOpens;
    private sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private readonly TestClock _clock = new();
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { });

    public MarketplaceReviewTests()
    {
        _settings = new(_dir);
        _history = new(_dir);
        _tools = new(new(), _settings, _history, new(Path.Combine(_dir, "mappings.json")), null, () => _settingsOpens++, new(_dir), _clock);
    }

    [Fact]
    public void NewAndLegacyProfilesRequireAnExplicitOptIn()
    {
        _settings.Load();
        Assert.Equal(LiveModePermissionMode.AlwaysAsk, _settings.Current.LiveModePermissionMode);
        File.WriteAllText(_settings.SettingsPath, """{"LiveModePermissionMode":"AutoExecute","AssistantName":"Test user","Hotkey":"Ctrl+Alt+J"}""");
        _settings.Load();
        Assert.Equal(LiveModePermissionMode.AlwaysAsk, _settings.Current.LiveModePermissionMode);
        Assert.Equal("Test user", _settings.Current.AssistantName);
        Assert.Equal("Ctrl+Alt+J", _settings.Current.Hotkey);
        _settings.SavePermissionMode(LiveModePermissionMode.AutoExecute);
        _settings.Load();
        Assert.Equal(LiveModePermissionMode.AutoExecute, _settings.Current.LiveModePermissionMode);
        _settings.SavePermissionMode(LiveModePermissionMode.AlwaysAsk);
        _settings.Load();
        Assert.False(_settings.Current.AutoExecuteOptedIn);
    }

    [Theory]
    [InlineData("open_url")] [InlineData("open_app")] [InlineData("type_text")]
    [InlineData("replace_selected_text")] [InlineData("run_workflow")] [InlineData("system_control")]
    [InlineData("window_action")] [InlineData("get_selected_text")] [InlineData("get_clipboard_text")]
    [InlineData("get_browser_context")]
    public void DefaultGatesDesktopActionsAndPrivateReads(string tool)
        => Assert.True(LiveModePermissionPolicy.RequiresConfirmation(tool, "close", "", _settings.Current.LiveModePermissionMode));

    private Task<Dictionary<string, object>> Remember() => _tools.ExecuteAsync("remember_intent",
        JsonSerializer.SerializeToElement(new { key = "test", value = "test value" }), default);
    private Task<Dictionary<string, object>> Confirm() => _tools.ExecuteAsync("confirm_sensitive_action", Empty, default);
    private bool WroteMemory()
    {
        var memory = new IntentMemoryService(_dir);
        memory.Load();
        return memory.Snapshot().Entries.Any(entry => entry.Key == "test" && entry.Value == "test value");
    }

    [Theory]
    [InlineData("yes")] [InlineData("sure")] [InlineData("confirm")] [InlineData("I did not say confirm action")]
    [InlineData("confirm action later")] [InlineData("do it")]
    public async Task AmbientOrPartialSpeechDoesNotAuthorize(string speech)
    {
        await Remember();
        Assert.Equal(false, (await Confirm())["ok"]);
        _tools.ObserveInput("confirm action", false);
        _tools.EndModelTurn();
        Assert.Equal(false, (await Confirm())["ok"]);
        _tools.ObserveInput(" later", true);
        _tools.ObserveInput(speech, true);
        Assert.Equal(false, (await Confirm())["ok"]);
        Assert.False(WroteMemory());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task FreshFinalApprovalExecutesOnceInEitherMessageOrder(bool toolFirst)
    {
        await Remember();
        if (toolFirst) Assert.Equal(false, (await Confirm())["ok"]);
        _tools.ObserveInput("Confirm", false);
        Assert.Equal(toolFirst, _tools.ObserveInput(" action.", true));
        Assert.Equal(true, (await Confirm())["ok"]);
        Assert.True(WroteMemory());
        Assert.Equal(false, (await Confirm())["ok"]);
    }

    [Fact]
    public async Task LocalChoiceBindsToExactlyOneRequestAndSession()
    {
        _tools.ObserveInput("confirm", false);
        await Remember();
        _tools.ObserveInput(" action", true);
        Assert.Equal(false, (await Confirm())["ok"]);
        var first = _tools.VisibleApproval()!.Value.Id;
        await Remember();
        Assert.Equal(first, _tools.VisibleApproval()!.Value.Id);
        _tools.ChooseInOverlay(first, false);
        await Remember();
        Assert.False(_tools.ChooseInOverlay(first, true));
        var next = _tools.VisibleApproval()!.Value.Id;
        Assert.True(_tools.ChooseInOverlay(next, true));
        _tools.ResetSession();
        Assert.Equal(false, (await Confirm())["ok"]);
        await Remember();
        Assert.True(_tools.ChooseInOverlay(_tools.VisibleApproval()!.Value.Id, true));
        Assert.Equal(true, (await Confirm())["ok"]);
    }

    [Fact]
    public async Task ReadThenWriteStillAsksInAutoMode()
    {
        _settings.SavePermissionMode(LiveModePermissionMode.AutoExecute);
        await _tools.ExecuteAsync("list_todos", Empty, default);
        _tools.EndModelTurn();
        Assert.Equal(true, (await Remember())["confirmation_required"]);
        Assert.False(WroteMemory());
        _tools.ResetSession();
        await Remember();
        Assert.True(WroteMemory());
    }

    [Theory]
    [InlineData("open_app", "")] [InlineData("open_url", "")] [InlineData("type_text", "")]
    [InlineData("replace_selected_text", "")] [InlineData("run_workflow", "")]
    [InlineData("window_action", "close")] [InlineData("system_control", "volume up")]
    [InlineData("press_key", "")] [InlineData("browser_action", "new tab")]
    public void DirectRoutinesStayPromptFreeOnlyWhenOptedIn(string name, string action)
    {
        Assert.False(LiveModePermissionPolicy.RequiresConfirmation(name, action, "", LiveModePermissionMode.AutoExecute));
        Assert.True(LiveModePermissionPolicy.RequiresConfirmation(name, action, "", LiveModePermissionMode.AlwaysAsk));
        Assert.True(LiveModePermissionPolicy.RequiresConfirmation(name, action, "", LiveModePermissionMode.AutoExecute, readPrivateContext: true));
    }

    [Fact]
    public async Task PersistedAutoExecuteRunsAWorkflowWithoutAskingPerStep()
    {
        _settings.SavePermissionMode(LiveModePermissionMode.AutoExecute);
        _settings.Load();
        async Task Run(string name, object args)
        {
            var result = await _tools.ExecuteAsync(name, JsonSerializer.SerializeToElement(args), default);
            Assert.Equal(true, result["ok"]);
            Assert.Equal(false, result["confirmation_required"]);
            Assert.Null(_tools.VisibleApproval());
        }
        await Run("open_app", new { app_name = "settings" });
        await Run("create_workflow", new { name = "sample routine", apps = "settings" });
        await Run("run_workflow", new { name = "sample routine" });
        Assert.Equal(2, _settingsOpens);
        await Run("add_todo", new { text = "sample task" });
        Assert.DoesNotContain(_history.Snapshot(), entry => entry.ConfirmationRequired);
        Assert.True(File.Exists(Path.Combine(_dir, "live-mode-todos.json")));
    }

    [Fact]
    public async Task ACompletedReadDoesNotMakeTheNextIndependentUserCommandAsk()
    {
        _settings.SavePermissionMode(LiveModePermissionMode.AutoExecute);
        _tools.ObserveInput("list my tasks", true);
        await _tools.ExecuteAsync("list_todos", Empty, default);
        _tools.EndModelTurn();
        _tools.ObserveInput("remember this new item", true);
        Assert.Equal(false, (await Remember())["confirmation_required"]);
        Assert.True(WroteMemory());
        Assert.Null(_tools.VisibleApproval());
    }

    [Fact]
    public async Task AutoExecuteNeverPreauthorizesASensitiveRequest()
    {
        _settings.SavePermissionMode(LiveModePermissionMode.AutoExecute);
        var result = await _tools.ExecuteAsync("request_sensitive_action",
            JsonSerializer.SerializeToElement(new { action = "lock screen" }), default);
        Assert.Equal(true, result["confirmation_required"]);
        Assert.NotNull(_tools.VisibleApproval());
        _tools.ObserveInput("yes", true);
        Assert.Equal(false, (await Confirm())["ok"]);
        _tools.CancelApproval();
        Assert.Null(_tools.VisibleApproval());
    }

    [Fact]
    public void LauncherUsesOnlyFixedInstalledLocation()
    {
        var local = Path.Combine(_dir, "local");
        Directory.CreateDirectory(local);
        var other = Path.Combine(local, "elsewhere.exe");
        File.WriteAllBytes(other, []);
        File.WriteAllText(Path.Combine(local, "runtime-profile.json"), JsonSerializer.Serialize(new { companionExecutable = other }));
        Assert.Null(InstalledRuntime.Find(local, InstalledRuntime.Companion));
        var exe = Path.Combine(local, "Programs", "Cursivis", InstalledRuntime.Companion);
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllBytes(exe, []);
        Assert.Equal(exe, InstalledRuntime.Find(local, InstalledRuntime.Companion));
        Assert.Null(InstalledRuntime.Find(local, other));
        Assert.Null(InstalledRuntime.Find(local, @"..\elsewhere.exe"));
        Assert.Null(InstalledRuntime.Find(@"\\invalid\test", InstalledRuntime.Companion));
    }

    [Fact]
    public void ClipboardExclusionsAndHistoryMigrationProtectDictation()
    {
        var data = ClipboardHelper.PrivateText("sample dictation");
        foreach (var format in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            Assert.Equal(new byte[4], Assert.IsType<MemoryStream>(data.GetData(format, false)).ToArray());
        var path = Path.Combine(_dir, "live-mode-action-history.json");
        File.WriteAllText(path, """[{"Action":"type_text","Detail":"sample dictation"}]""");
        _history.Load();
        _history.Add("replace_selected_text", "sample dictation", true);
        Assert.All(_history.Snapshot(), entry => Assert.Empty(entry.Detail));
        Assert.DoesNotContain("sample dictation", File.ReadAllText(path));
    }

    [Fact]
    public async Task OutputAndTurnEndAreNotMicrophoneConsentAndOldApprovalExpires()
    {
        using var live = new GeminiLiveConversationService(new(), _settings, new(_dir));
        live.SetConsentHandlers(_tools.ObserveInput, _tools.EndModelTurn, _tools.ResetSession, _tools.CancelApproval, _tools.MarkContextRead);
        await Remember();
        await live.HandleServerMessageAsync("""{"serverContent":{"outputTranscription":{"text":"confirm action","finished":true}}}""", default);
        await live.HandleServerMessageAsync("""{"serverContent":{"inputTranscription":{"text":"confirm action"},"turnComplete":true}}""", default);
        Assert.Equal(false, (await Confirm())["ok"]);
        var shown = _tools.VisibleApproval()!.Value.Id;
        _clock.Now = _clock.Now.AddMinutes(1);
        Assert.False(_tools.ChooseInOverlay(shown, true));
        Assert.Null(_tools.VisibleApproval());
        Assert.Equal(false, (await Confirm())["ok"]);
        Assert.False(WroteMemory());
    }

    [Fact]
    public async Task GuideIsPendingOnlyForFreshProfilesUntilDismissal()
    {
        var service = new Cursivis.Companion.Services.SettingsService(_dir);
        Assert.Null(await service.TryLoadSettingsAsync());
        await service.SaveGoTriggerShortcutAsync("Ctrl+Alt+J");
        var fresh = (await service.TryLoadSettingsAsync())!.Value;
        Assert.True(fresh.ShowSetupGuide);
        await service.SaveSettingsAsync(fresh with { ShowSetupGuide = false });
        var reopened = (await service.TryLoadSettingsAsync())!.Value;
        Assert.False(reopened.ShowSetupGuide);
        Assert.Equal("Ctrl+Alt+J", reopened.GoTriggerShortcut);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"goTriggerShortcut":"Ctrl+Alt+K"}""");
        Assert.False((await service.TryLoadSettingsAsync())!.Value.ShowSetupGuide);
    }

    [Theory]
    [InlineData(true, true)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(false, false)]
    public void GuideDescribesOnlyUnavailableCurrentBindings(bool startWorks, bool stopWorks)
    {
        var now = DateTime.UtcNow;
        var registered = new MainWindow.HotkeyRegistrationStatus(now, true, true, true, startWorks, stopWorks, "Ctrl+Alt+Q", "Ctrl+Alt+X");
        var message = MainWindow.ShortcutConflict("Ctrl+Alt+Q", "Ctrl+Alt+X", registered, now);
        if (startWorks && stopWorks) Assert.Null(message);
        else
        {
            Assert.Contains("Live Mode tile", message);
            Assert.Contains("Capture, then Connect", message);
            Assert.Equal(!startWorks, message!.Contains("Ctrl+Alt+Q"));
            Assert.Equal(!stopWorks, message.Contains("Ctrl+Alt+X"));
        }
        Assert.Null(MainWindow.ShortcutConflict("Ctrl+Alt+I", "Ctrl+Alt+U", registered, now));
        Assert.Null(MainWindow.ShortcutConflict("Ctrl+Alt+Q", "Ctrl+Alt+X", registered, now.AddMinutes(1)));
        Assert.Null(MainWindow.ShortcutConflict("Ctrl+Alt+Q", "Ctrl+Alt+X", registered, null));
    }

    [Fact]
    public void OnlyDeniedLoginRegistrationIsOptional()
    {
        Assert.False(StartupPolicy.TryRegister(() => throw new UnauthorizedAccessException()));
        Assert.Throws<IOException>(() => StartupPolicy.TryRegister(() => throw new IOException()));
    }

    public void Dispose()
    {
        _tools.Dispose();
        Directory.Delete(_dir, true);
    }
}
