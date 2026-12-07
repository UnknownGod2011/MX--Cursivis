namespace Cursivis.Security;

internal static class StartupPolicy
{
    // Only login registration is optional. Never ignore a denied install, launch, or IPC check.
    internal static bool TryRegister(Action register)
    {
        try { register(); return true; }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
