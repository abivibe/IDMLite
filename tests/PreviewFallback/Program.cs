using IDMLite.Core.Resolvers;

var dir = AppContext.BaseDirectory;
var marker = Path.Combine(dir, "extractor.calls");
if (args.Length == 0)
{
    var sandbox = Directory.CreateTempSubdirectory("IDMLite-test-");
    try
    {
        foreach (var file in Directory.GetFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (name is "idm_social_engine.exe" or "yt-dlp.exe") continue;
            File.Copy(file, Path.Combine(sandbox.FullName, name));
        }
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(sandbox.FullName, "PreviewFallback.exe"), "test");
        start.Environment["IDMLITE_DATA_DIR"] = sandbox.FullName;
        using var test = System.Diagnostics.Process.Start(start)!;
        await test.WaitForExitAsync();
        if (test.ExitCode != 0) throw new Exception("Preview test failed");
    }
    finally { sandbox.Delete(true); }
    return;
}
if (args[0] != "test")
{
    if (args[0] == "probe")
    {
        if (args[1].EndsWith("slow")) await Task.Delay(15000);
        Console.WriteLine(args[1].EndsWith("fast")
            ? """{"success":true,"suggestedFileName":"native.mp4","fileSize":123}"""
            : """{"success":false}""");
    }
    else
    {
        File.AppendAllLines(marker, new[] { Path.GetTempPath() });
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "_MEI-test"), "test");
        Console.WriteLine("""{"title":"fallback","filesize":321,"ext":"mp4"}""");
    }
    return;
}

// Run copies of this test host as offline stand-ins for both external tools.
var hosts = new[] { "idm_social_engine.exe", "yt-dlp.exe" };
var created = new List<string>();
try
{
    File.Delete(marker);
    foreach (var host in hosts)
    {
        var path = Path.Combine(dir, host);
        File.Copy(Environment.ProcessPath!, path);
        created.Add(path);
    }
    var manager = new LinkResolverManager();
    foreach (var mode in new[] { "fast", "fail", "slow" })
    {
        var result = await manager.ResolveMediaPreviewAsync("https://www.youtube.com/watch?v=1234567" + mode)
            .WaitAsync(TimeSpan.FromSeconds(10));
        var calls = File.Exists(marker) ? File.ReadAllLines(marker) : Array.Empty<string>();
        var expected = mode == "fast" ? 0 : mode == "fail" ? 1 : 2;
        if (!result.IsSuccess || result.SuggestedFileName != (expected == 0 ? "native.mp4" : "fallback.mp4")
            || calls.Length != expected || calls.Any(Directory.Exists))
            throw new Exception($"Unexpected preview {mode} {result.SuggestedFileName} calls={calls.Length}");
        Console.WriteLine($"PASS: {mode} preview, {expected} cumulative extractor calls, no leftovers");
    }
}
finally
{
    foreach (var path in created) File.Delete(path);
    File.Delete(marker);
}
