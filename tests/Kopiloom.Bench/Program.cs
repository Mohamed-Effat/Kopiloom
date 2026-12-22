using System.Diagnostics;
using System.Globalization;

const string Usage = """
    Times one copy of a folder tree and checks that the copy has the same files and bytes as the source.

      kopiloom-bench --source <folder> --dest <folder> [--tool robocopy|kopiloom] [--threads 16] [--kopiloom <kopiloom.exe>]

    Each run copies into a new folder under --dest named bench-<tool>-<time> and appends a line to
    <dest>\bench-results.csv. Nothing is deleted.
    """;

var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (int i = 0; i + 1 < args.Length; i += 2)
{
    if (!args[i].StartsWith("--")) { Console.Error.WriteLine(Usage); return 2; }
    options[args[i][2..]] = args[i + 1];
}

if (!options.TryGetValue("source", out string? source) || !options.TryGetValue("dest", out string? dest))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

source = Path.GetFullPath(source).TrimEnd('\\');
dest = Path.GetFullPath(dest).TrimEnd('\\');
string tool = options.GetValueOrDefault("tool", "robocopy").ToLowerInvariant();
int threads = int.Parse(options.GetValueOrDefault("threads", "16"), CultureInfo.InvariantCulture);

if (!Directory.Exists(source))
{
    Console.Error.WriteLine($"Source not found: {source}");
    return 2;
}
if (IsInside(dest, source) || IsInside(source, dest))
{
    Console.Error.WriteLine("The source and the destination must not contain each other.");
    return 2;
}
if (tool is not ("robocopy" or "kopiloom"))
{
    Console.Error.WriteLine($"Unknown tool: {tool}");
    return 2;
}

Console.WriteLine($"Measuring {source} ...");
var expected = Measure(source);
Console.WriteLine($"  {expected.Files:N0} files, {expected.Bytes / 1e9:N2} GB");

string runDir = Path.Combine(dest, $"bench-{tool}-{DateTime.Now:yyyyMMdd-HHmmss}");
Directory.CreateDirectory(runDir);

var start = new ProcessStartInfo { UseShellExecute = false, RedirectStandardOutput = true };
string output;
if (tool == "robocopy")
{
    start.FileName = "robocopy.exe";
    foreach (string a in new[] { source, runDir, "/E", "/COPY:DAT", "/DCOPY:DAT", "/XJ", "/R:1", "/W:1",
                                 $"/MT:{threads}", "/NP", "/NFL", "/NDL", "/NJH", "/NJS" })
        start.ArgumentList.Add(a);
    output = runDir;
}
else
{
    // kopiloom copy places the source folder inside the destination, as Explorer does.
    start.FileName = options.GetValueOrDefault("kopiloom", "kopiloom.exe");
    foreach (string a in new[] { "copy", source, runDir, "--workers", threads.ToString(CultureInfo.InvariantCulture), "--wait" })
        start.ArgumentList.Add(a);
    output = Path.Combine(runDir, Path.GetFileName(source));
}

Console.WriteLine($"Copying with {tool} into {runDir} ...");
var clock = Stopwatch.StartNew();
using (var process = Process.Start(start)!)
{
    process.OutputDataReceived += (_, _) => { };
    process.BeginOutputReadLine();
    process.WaitForExit();
    clock.Stop();
    int exitCode = process.ExitCode;
    bool succeeded = tool == "robocopy" ? exitCode < 8 : exitCode == 0;

    var actual = Directory.Exists(output) ? Measure(output) : (Files: 0L, Bytes: 0L);
    bool match = actual == expected;
    double seconds = clock.Elapsed.TotalSeconds;
    double mbPerSecond = actual.Bytes / 1048576.0 / Math.Max(seconds, 0.001);

    Console.WriteLine($"  exit code {exitCode} ({(succeeded ? "success" : "failure")})");
    Console.WriteLine($"  {clock.Elapsed:hh\\:mm\\:ss}, {mbPerSecond:N1} MB/s");
    Console.WriteLine($"  copy has {actual.Files:N0} files, {actual.Bytes / 1e9:N2} GB: {(match ? "matches the source" : "DOES NOT MATCH the source")}");

    string results = Path.Combine(dest, "bench-results.csv");
    if (!File.Exists(results))
        File.WriteAllText(results, "time,tool,threads,source,files,bytes,seconds,mb_per_s,exit_code,match\n");
    File.AppendAllText(results, string.Join(',',
        DateTime.Now.ToString("s", CultureInfo.InvariantCulture), tool, threads, $"\"{source}\"",
        expected.Files, expected.Bytes, seconds.ToString("F1", CultureInfo.InvariantCulture),
        mbPerSecond.ToString("F1", CultureInfo.InvariantCulture), exitCode, match) + "\n");

    return succeeded && match ? 0 : 1;
}

static bool IsInside(string path, string folder) =>
    path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
    path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

static (long Files, long Bytes) Measure(string root)
{
    var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
    long files = 0, bytes = 0;
    foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
    {
        files++;
        bytes += file.Length;
    }
    return (files, bytes);
}
