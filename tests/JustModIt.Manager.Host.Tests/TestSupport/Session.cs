using System.Runtime.CompilerServices;

namespace JustModIt.Manager.Host.Tests.TestSupport;

/// <summary>Stands in for the user's session, which gives every process of the app its runtime folder on Linux and which a container lacks.</summary>
internal static class Session
{
    [ModuleInitializer]
    internal static void Start()
    {
        if (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is null)
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", Path.GetTempPath());
        }
    }
}
