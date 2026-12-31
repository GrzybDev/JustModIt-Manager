namespace JustModIt.Manager.Agent.Tests.TestSupport;

internal static class SharedFile
{
    /// <summary>Reads a file that a running service may replace meanwhile, when Windows refuses a plain read.</summary>
    /// <param name="path">The file.</param>
    public static string ReadText(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }
}
