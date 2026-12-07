using Microsoft.Win32;
using Cursivis.Security;
using System.IO;

namespace Cursivis.Companion.Services;

public sealed class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CursivisHotkeyHost";
    private readonly HotkeyHostService _hotkeyHostService = new();

    public async Task<bool> EnsureRegisteredAsync()
    {
        var launchCommand = await BuildLaunchCommandAsync();
        if (string.IsNullOrWhiteSpace(launchCommand)) return false;

        return StartupPolicy.TryRegister(() =>
        {
            using var read = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            if (string.Equals(read?.GetValue(ValueName) as string, launchCommand, StringComparison.Ordinal)) return;
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                ?? throw new UnauthorizedAccessException("Startup registration is not writable.");
            key.SetValue(ValueName, launchCommand, RegistryValueKind.String);
        });
    }

    private async Task<string?> BuildLaunchCommandAsync()
    {
        var executablePath = await _hotkeyHostService.TryResolveExecutablePathAsync();

        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return null;
        }

        return $"\"{executablePath}\"";
    }
}
