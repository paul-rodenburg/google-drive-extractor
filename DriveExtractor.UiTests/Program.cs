using System.IO;
using DriveExtractor.UiTests;

string? executable = null;
var names = Suite.Names;
for (int i = 0; i < args.Length; i += 2)
{
    if (i + 1 == args.Length || args[i] is not ("--app" or "--suite"))
        throw new ArgumentException($"Expected --app PATH to the DriveExtractor.exe under test or --suite {string.Join('|', Suite.Names)}.");
    if (args[i] == "--app") executable = Path.GetFullPath(args[i + 1]);
    else names = [args[i + 1]];
}

// Three app instances at a time keep the interface responsive on smaller machines.
int failed = 0;
Parallel.ForEach(names, new ParallelOptions { MaxDegreeOfParallelism = 3 }, name =>
{
    if (!Suite.Run(name, executable)) Interlocked.Increment(ref failed);
});
Console.WriteLine(failed == 0 ? "All UI checks passed." : $"{failed} UI suites failed.");
return failed == 0 ? 0 : 1;
