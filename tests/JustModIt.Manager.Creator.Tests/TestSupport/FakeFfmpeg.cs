namespace JustModIt.Manager.Creator.Tests.TestSupport;

/// <summary>What FFmpeg writes for the runs the creator adds itself, in place of <see cref="Core.Tests.TestSupport.FakeModuleRunner"/>'s tool.</summary>
internal static class FakeFfmpeg
{
    /// <summary>Joins the pieces that a list names, and lists twenty seconds of frames for any film.</summary>
    /// <param name="args">The run's arguments.</param>
    /// <param name="files">What the files hold, by module path.</param>
    /// <returns>Null for any other run.</returns>
    public static string? Write(IReadOnlyList<string> args, IReadOnlyDictionary<string, string> files) =>
        args.Contains("framemd5") ? Frames(200)
        : args[0].EndsWith("parts.txt", StringComparison.Ordinal)
            ? string.Concat(files[args[0]].Split('\n').Where(line => line.StartsWith("file ", StringComparison.Ordinal)).Select(line => files[line[5..]]))
        : null;

    /// <summary>The list of a film's frames, ten a second.</summary>
    /// <param name="count">How many it has.</param>
    /// <param name="codec">The picture's codec.</param>
    public static string Frames(int count, string codec = "h264") => $"#tb 0: 1/10\n#codec_id 0: {codec}\n#dimensions 0: 1920x1080\n" + string.Concat(Enumerable.Range(0, count).Select(frame => $"0, {frame}, {frame}, 1, 1, hash\n"));
}
