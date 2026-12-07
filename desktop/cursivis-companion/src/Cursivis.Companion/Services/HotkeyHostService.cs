using Cursivis.Security;
using System.Diagnostics;
using System.IO;

namespace Cursivis.Companion.Services;

public sealed class HotkeyHostService
{

    public async Task EnsureRunningAsync()
    {
        var executablePath = await TryResolveExecutablePathAsync();
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return;
        }

        var existing = Process.GetProcessesByName("Cursivis.HotkeyHost")
            .FirstOrDefault(process =>
            {
                try
                {
                    return string.Equals(process.MainModule?.FileName, executablePath, StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    return false;
                }
            });

        if (existing is not null)
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    public async Task RestartAsync()
    {
        var executablePath = await TryResolveExecutablePathAsync();
        if (executablePath is null) return;
        var existingProcesses = Process.GetProcessesByName("Cursivis.HotkeyHost");
        foreach (var process in existingProcesses)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(executablePath) &&
                    !string.Equals(process.MainModule?.FileName, executablePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            catch
            {
                // Keep reconnect usable if one stale process cannot be inspected.
            }
        }

        await EnsureRunningAsync();
    }

    public Task<string?> TryResolveExecutablePathAsync() =>
        Task.FromResult(InstalledRuntime.Find(InstalledRuntime.HotkeyHost));
}
