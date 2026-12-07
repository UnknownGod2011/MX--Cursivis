#nullable enable
using System.Diagnostics;
using System.IO;
using System.Security;

namespace Cursivis.Security;

internal static class InstalledRuntime
{
    internal const string Companion = @"app\companion\Cursivis.Companion.exe";
    internal const string HotkeyHost = @"app\hotkey-host\Cursivis.HotkeyHost.exe";
    internal static string? Find(string relativeFile) =>
        Find(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), relativeFile);

    // Only callers in the binary supply the relative name. Never derive a launch target from the user profile.
    internal static string? Find(string localAppData, string relativeFile)
    {
        try
        {
            if (!Path.IsPathFullyQualified(localAppData) || localAppData.StartsWith(@"\\", StringComparison.Ordinal)
                || new DriveInfo(Path.GetPathRoot(localAppData)!).DriveType == DriveType.Network
                || Path.IsPathRooted(relativeFile) || relativeFile.Contains(':')
                || relativeFile.Split('\\', '/').Any(part => part is "" or "." or ".."))
                return null;

            var path = Path.GetFullPath(Path.Combine(localAppData, "Programs", "Cursivis", relativeFile));
            var chain = new Stack<string>();
            for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
                chain.Push(current);
            // Check parents first, before resolving anything beneath a junction.
            foreach (var current in chain)
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
            }
            return File.Exists(path) ? path : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static ProcessStartInfo? CompanionStartInfo()
    {
        var path = Find(Companion);
        if (path is null) return null;
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("--background");
        return info;
    }

    internal static bool TryStartCompanion()
    {
        try
        {
            var info = CompanionStartInfo();
            if (info is null) return false;
            using var started = Process.Start(info);
            return started is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                      or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
