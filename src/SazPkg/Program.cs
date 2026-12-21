// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SazPkg;

internal sealed class Options
{
    internal string Command = "", Input = "";
    internal string? Output, Report;
    internal readonly List<string> Includes = [], Excludes = [];
    internal bool Json, Quiet, Resume, PerPackage, Recursive, HashPackages;
    internal int Workers = Math.Min(4, Environment.ProcessorCount);
    internal long MaxFileBytes = 2048L * 1024 * 1024, MaxTotalBytes = 64L * 1024 * 1024 * 1024;
}
internal sealed record Failure(int? Index, string? Name, string Message);
internal sealed class Work
{
    internal required string Path;
    internal Package? Package;
    internal readonly List<Entry> Selected = [];
    internal readonly List<Failure> Errors = [];
    internal string Status = "pending";
    internal string? Hash;
    internal int Verified, Extracted, Existing;
    internal long BytesVerified;
}

internal static class Program
{
    internal const string ToolVersion = "1.0.0";
    private static readonly object ConsoleLock = new();
    private static readonly CancellationTokenSource Stop = new();
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Stop.Cancel(); };
        bool interactive = false;
        try
        {
            if (args.Length == 0 || (args.Length == 1 && (File.Exists(args[0]) || Directory.Exists(args[0]))))
            {
                if (Console.IsInputRedirected) { Help(); return args.Length == 0 ? 2 : Run(Parse(["info", args[0]])); }
                interactive = true;
                args = Interactive(args.Length == 1 ? args[0] : null);
            }
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Help(); return 0; }
            if (args[0] == "--version") { Console.WriteLine("SAZ-PKG " + ToolVersion); return 0; }
            return Run(Parse(args));
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled. No unverified file was committed."); return 130; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine("ERROR: " + e.Message); return e is ArgumentException ? 2 : 1;
        }
        finally
        {
            if (interactive) { Console.WriteLine("\n按 Enter 关闭 / Press Enter to close."); Console.ReadLine(); }
        }
    }

    private static string[] Interactive(string? input)
    {
        Console.WriteLine("SAZ-PKG " + ToolVersion + "  |  只读解包 / read-only extraction\n");
        if (input is null)
        {
            Console.Write("输入 .pkg 文件或包含 .pkg 的目录（可拖入窗口）: ");
            input = Console.ReadLine()?.Trim().Trim('"');
        }
        if (string.IsNullOrWhiteSpace(input)) return [];
        Console.Write("1=解包 extract   2=完整校验 verify   3=清单 list [1]: ");
        string command = Console.ReadLine()?.Trim() switch { "2" => "verify", "3" => "list", _ => "extract" };
        var args = new List<string> { command, input };
        if (command == "extract")
        {
            string fallback = Path.Combine(AppContext.BaseDirectory, "extracted");
            Console.Write($"输出目录（不能在游戏源目录内）[{fallback}]: ");
            string? output = Console.ReadLine()?.Trim().Trim('"');
            args.AddRange(["--out", string.IsNullOrWhiteSpace(output) ? fallback : output]);
            Console.Write("仅提取匹配项，多个用分号分隔（如 *.ltb;*.dtx;*.mtr；空=全部）: ");
            foreach (string pattern in (Console.ReadLine() ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                args.AddRange(["--include", pattern]);
            Console.Write("校验并跳过已有相同文件？ y/N: ");
            if (string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase)) args.Add("--resume");
        }
        return args.ToArray();
    }
    private static void Help()
    {
        Console.WriteLine("""
        SAZ-PKG 1.0.0 — local/offline SAZ version-3 asset extractor
        不启动游戏，不改源文件；每个输出都必须通过原大小 + MD5 校验。

        SAZ-PKG info    <file.pkg|directory> [--json]
        SAZ-PKG list    <file.pkg|directory> [--include "*.ltb"] [--json]
        SAZ-PKG verify  <file.pkg|directory> [--report report.json]
        SAZ-PKG extract <file.pkg|directory> --out <directory> [--resume]

        --include GLOB       Include matching original resource paths (repeatable, OR).
        --exclude GLOB       Exclude matching paths (repeatable). * also matches /.
        --per-package        Preserve a separate package-name folder under --out.
        --resume             Re-hash existing outputs; skip only matching size + MD5.
        --recursive          Scan source subdirectories; reject reparse points.
        --workers N          Parallel packages, 1..16 (default: up to 4).
        --hash-packages      Add source-package SHA-256 to the report (extra read).
        --max-file-mib N     Per-resource limit, default 2048 MiB.
        --max-total-gib N    Selected resource limit, default 64 GiB.
        --report FILE        Atomic JSON report; existing reports are never overwritten.
        --json               Machine-readable stdout. Diagnostics go to stderr.
        --quiet              Suppress per-package progress (not errors).
        --version            Print tool version.

        Filters ignore case; content keys retain original filename casing.
        Folder scans are non-recursive by default. Original .pkg basenames matter.
        Empty files are reported as placeholders, NOT validated archives.
        Unknown versions/flags/chunk modes fail closed. No repacking or format conversion.
        Exit codes: 0=all selected work succeeded; 1=data/I/O error; 2=usage; 130=cancelled.
        Double-click or drop a package/folder onto the EXE for the Chinese console menu.
        """);
    }
    private static Options Parse(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("info" or "list" or "verify" or "extract"))
            throw new ArgumentException("Expected info/list/verify/extract and an input file or directory. Use --help.");
        var o = new Options { Command = args[0], Input = Path.GetFullPath(args[1]) };
        for (int i = 2; i < args.Length; ++i)
        {
            string Value() { if (++i >= args.Length) throw new ArgumentException("Missing option value."); return args[i]; }
            int Integer(int min, int max)
            {
                if (!int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
                    throw new ArgumentException($"Option requires an integer from {min} to {max}.");
                return n;
            }
            switch (args[i])
            {
                case "--out": o.Output = Path.GetFullPath(Value()); break;
                case "--report": o.Report = Path.GetFullPath(Value()); break;
                case "--include": o.Includes.Add(Value()); break;
                case "--exclude": o.Excludes.Add(Value()); break;
                case "--workers": o.Workers = Integer(1, 16); break;
                case "--max-file-mib": o.MaxFileBytes = Integer(1, 4096) * 1024L * 1024; break;
                case "--max-total-gib": o.MaxTotalBytes = Integer(1, 1024) * 1024L * 1024 * 1024; break;
                case "--json": o.Json = true; break;
                case "--quiet": o.Quiet = true; break;
                case "--resume": o.Resume = true; break;
                case "--per-package": o.PerPackage = true; break;
                case "--recursive": o.Recursive = true; break;
                case "--hash-packages": o.HashPackages = true; break;
                default: throw new ArgumentException("Unknown option: " + args[i]);
            }
        }
        if (o.Command == "extract" && o.Output is null) throw new ArgumentException("extract requires --out. Source directories are never used as output.");
        if (o.Command != "extract" && (o.Output is not null || o.Resume || o.PerPackage)) throw new ArgumentException("--out, --resume, and --per-package are extraction-only options.");
        return o;
    }
    private static List<string> Discover(Options o)
    {
        SafeNames.CheckAncestors(o.Input);
        if (File.Exists(o.Input)) return [o.Input];
        if (!Directory.Exists(o.Input)) throw new FileNotFoundException("Input does not exist: " + o.Input);
        var paths = new List<string>();
        var pending = new Stack<string>(); pending.Push(o.Input);
        int directoriesVisited = 0;
        while (pending.Count != 0)
        {
            string dir = pending.Pop();
            if (++directoriesVisited > 10000) throw new IOException("Source scan exceeds 10,000 directories.");
            foreach (string path in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.OrdinalIgnoreCase))
            {
                FileAttributes attr = File.GetAttributes(path);
                bool isDir = (attr & FileAttributes.Directory) != 0;
                if (isDir && !o.Recursive) continue;
                if (!isDir && !Path.GetExtension(path).Equals(".pkg", StringComparison.OrdinalIgnoreCase)) continue;
                if ((attr & FileAttributes.ReparsePoint) != 0) throw new IOException("Source scan encountered a reparse point: " + path);
                if (isDir) pending.Push(path); else paths.Add(Path.GetFullPath(path));
                if (paths.Count + pending.Count > 10000) throw new IOException("Source scan exceeds 10,000 packages/directories.");
            }
        }
        if (paths.Count == 0) throw new FileNotFoundException("No .pkg files found.");
        paths.Sort(StringComparer.OrdinalIgnoreCase); return paths;
    }
    private static Regex[] Patterns(List<string> patterns) => patterns.Select(p =>
    {
        if (p.Length == 0 || p.Length > 32700) throw new ArgumentException("Empty or excessive filter.");
        string re = "\\A" + Regex.Escape(p.Replace('\\', '/')).Replace("\\*", ".*").Replace("\\?", ".") + "\\z";
        return new Regex(re, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(2));
    }).ToArray();
    private static bool Match(string name, Regex[] include, Regex[] exclude)
    {
        name = name.Replace('\\', '/');
        return (include.Length == 0 || include.Any(p => p.IsMatch(name))) && !exclude.Any(p => p.IsMatch(name));
    }
    private static string Relative(Work w, Entry e, Options o) => SafeNames.Relative(o.PerPackage
        ? Path.GetFileNameWithoutExtension(w.Path) + "/" + e.Name : e.Name);

    private static int Run(Options o)
    {
        var timer = Stopwatch.StartNew();
        List<string> paths = Discover(o);
        var sourceDirectories = paths.Select(p => Path.GetDirectoryName(p)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (Directory.Exists(o.Input)) sourceDirectories.Add(o.Input);
        foreach (string? writePath in new[] { o.Output, o.Report })
        {
            if (writePath is null) continue;
            if (sourceDirectories.Any(d => SafeNames.Within(writePath, d)))
                throw new IOException("Writing inside a source/game directory is prohibited. Choose a separate output/report directory.");
            SafeNames.CheckAncestors(writePath);
        }
        if (o.Report is not null && SafeNames.Attributes(o.Report) is not null) throw new IOException("Report already exists; choose a new report path.");
        if (o.Output is not null && sourceDirectories.Any(d => SafeNames.Within(d, o.Output)))
            throw new IOException("Source and output directory trees must not overlap.");
        Regex[] include = Patterns(o.Includes), exclude = Patterns(o.Excludes);
        var work = new List<Work>();
        SafeOutput? output = null;
        bool cancelled = false;
        try
        {
            long metadataEntries = 0, metadataBytes = 0;
            foreach (string path in paths)
            {
                Stop.Token.ThrowIfCancellationRequested();
                var w = new Work { Path = path }; work.Add(w);
                try
                {
                    w.Package = Package.Open(path);
                    w.Selected.AddRange(w.Package.Entries.Where(e => Match(e.Name, include, exclude)));
                    metadataEntries += w.Package.Entries.Count; metadataBytes += w.Package.IndexBytes;
                    w.Status = w.Package.Placeholder ? "empty_placeholder" : "metadata_valid";
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                { w.Status = "error"; w.Errors.Add(new Failure(null, null, ex.Message)); }
                if (metadataEntries > 1_000_000 || metadataBytes > 512L * 1024 * 1024)
                    throw new IOException("Aggregate metadata budget exceeded (1 million entries / 512 MiB). Select a smaller source directory.");
            }
            long selectedBytes = work.Sum(w => w.Selected.Sum(e => (long)e.Size));
            int selectedCount = work.Sum(w => w.Selected.Count);
            if (o.Command is "extract" or "verify")
            {
                if (selectedBytes > o.MaxTotalBytes) throw new IOException("Selected resources exceed --max-total-gib.");
                if (selectedCount == 0 && work.Any(w => w.Package?.Entries.Count > 0))
                    throw new IOException("No resources matched the filters. No payload was verified or extracted.");
                if (o.Command == "extract")
                {
                    if (work.Any(w => w.Errors.Count != 0)) throw new IOException("Extraction did not start: " + string.Join(" | ", work.Where(w => w.Errors.Count != 0).Take(8).Select(w => Path.GetFileName(w.Path) + ": " + w.Errors[0].Message)));
                    var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var allFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Work w in work)
                        foreach (Entry e in w.Selected)
                        {
                            if (!e.Supported) throw new NotSupportedException("Unsupported resource mode: " + e.Name);
                            if (e.Size > o.MaxFileBytes) throw new IOException("Resource exceeds --max-file-mib: " + e.Name);
                            string relative = Relative(w, e, o);
                            if (!targets.Add(relative)) throw new IOException("Case-insensitive output collision: " + relative + ". Use --per-package when appropriate.");
                            allFiles.Add(relative);
                            if (o.Report is not null && string.Equals(Path.GetFullPath(Path.Combine(o.Output!, relative)), o.Report, StringComparison.OrdinalIgnoreCase))
                                throw new IOException("Report path collides with an extracted resource.");
                        }
                    foreach (string file in allFiles)
                        for (string? parent = Path.GetDirectoryName(file); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                            if (allFiles.Contains(parent)) throw new IOException("File/directory output collision: " + parent);
                    if (o.Report is not null && SafeNames.Within(o.Report, o.Output!))
                    {
                        string rel = Path.GetRelativePath(o.Output!, o.Report);
                        if (rel == "." || allFiles.Any(f => string.Equals(f, rel, StringComparison.OrdinalIgnoreCase)
                            || f.StartsWith(rel + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            || rel.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                            throw new IOException("Report path has a file/directory collision with extracted resources.");
                    }
                    output = new SafeOutput(o.Output!);
                    long needed = 0;
                    foreach (Work w in work)
                        foreach (Entry e in w.Selected)
                        {
                            string relative = Relative(w, e, o); output.Preflight(relative, o.Resume);
                            if (SafeNames.Attributes(output.Target(relative)) is null) needed += e.Size;
                        }
                    if (new DriveInfo(Path.GetPathRoot(output.Root)!).AvailableFreeSpace < needed + 64L * 1024 * 1024)
                        throw new IOException("Insufficient free space for the selected uncompressed resources plus 64 MiB reserve.");
                }
                int finished = 0;
                try
                {
                    Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = o.Workers, CancellationToken = Stop.Token }, w =>
                    {
                        if (w.Package is null) return;
                        if (o.HashPackages) w.Hash = w.Package.Sha256();
                        if (w.Package.Placeholder)
                        {
                            if (!o.Quiet) Log("PLACEHOLDER (0 bytes; not an archive): " + Path.GetFileName(w.Path));
                            return;
                        }
                        foreach (Entry e in w.Selected)
                        {
                            Stop.Token.ThrowIfCancellationRequested();
                            try
                            {
                                if (output is not null)
                                {
                                    string relative = Relative(w, e, o);
                                    if (o.Resume && output.ExistingMatches(relative, e, Stop.Token)) { w.Existing++; continue; }
                                    output.WriteAtomic(relative, stream => w.Package.Decode(e, stream, o.MaxFileBytes, Stop.Token));
                                    w.Extracted++;
                                }
                                else w.Package.Decode(e, Stream.Null, o.MaxFileBytes, Stop.Token);
                                w.Verified++; w.BytesVerified += e.Size;
                            }
                            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                            {
                                w.Errors.Add(new Failure(e.Index, e.Name, ex.Message));
                                Log("ERROR " + Path.GetFileName(w.Path) + " | " + SafeText(e.Name) + " | " + ex.Message);
                            }
                        }
                        w.Status = w.Errors.Count != 0 ? "error" : w.Selected.Count == 0 ? "no_matching_entries" : "complete";
                        int done = Interlocked.Increment(ref finished);
                        if (!o.Quiet) Log($"[{done}/{work.Count(w => w.Package is { Placeholder: false })}] {Path.GetFileName(w.Path)}: MD5 OK {w.Verified}, extracted {w.Extracted}, existing OK {w.Existing}, errors {w.Errors.Count}");
                    });
                }
                catch (OperationCanceledException) { cancelled = true; }
            }
            else if (o.HashPackages)
            {
                foreach (Work w in work) if (w.Package is not null) w.Hash = w.Package.Sha256();
            }
            timer.Stop();
            if (o.Report is not null)
            {
                using var reportOutput = new SafeOutput(Path.GetDirectoryName(o.Report)!);
                reportOutput.WriteAtomic(Path.GetFileName(o.Report), stream => WriteJson(stream, o, work, timer.Elapsed.TotalSeconds, cancelled, o.Command == "list"));
            }
            if (o.Json) WriteJson(Console.OpenStandardOutput(), o, work, timer.Elapsed.TotalSeconds, cancelled, o.Command == "list");
            else if (o.Command == "list")
            {
                Console.WriteLine("package\tbytes\tstored\tflags\tmd5\tname");
                foreach (Work w in work) foreach (Entry e in w.Selected)
                    Console.WriteLine($"{SafeText(Path.GetFileName(w.Path))}\t{e.Size}\t{e.StoredSize}\t0x{e.Flags:x}\t{e.Md5Hex}\t{SafeText(e.Name)}");
            }
            else if (o.Command == "info")
            {
                foreach (Work w in work)
                    Console.WriteLine($"{Path.GetFileName(w.Path)}: {w.Status}; version={w.Package?.Version}; entries={w.Package?.Entries.Count}; selected={w.Selected.Count}; unpacked={w.Package?.TotalBytes}; data_base={w.Package?.DataBase}");
            }
            else
            {
                Console.WriteLine($"{(cancelled ? "CANCELLED" : work.Any(w => w.Errors.Count != 0) ? "FAILED" : "OK")} | archives={work.Count(w => w.Package is { Placeholder: false })}, placeholders={work.Count(w => w.Package?.Placeholder == true)}, selected={selectedCount}, MD5_verified={work.Sum(w => w.Verified)}, extracted={work.Sum(w => w.Extracted)}, existing_verified={work.Sum(w => w.Existing)}, errors={work.Sum(w => w.Errors.Count)}, seconds={timer.Elapsed.TotalSeconds:F2}");
            }
            foreach (Work w in work) foreach (Failure e in w.Errors.Where(e => e.Index is null)) Log("ERROR " + Path.GetFileName(w.Path) + ": " + e.Message);
            return cancelled ? 130 : work.Any(w => w.Errors.Count != 0) ? 1 : 0;
        }
        finally { output?.Dispose(); foreach (Work w in work) w.Package?.Dispose(); }
    }
    private static void Log(string text) { lock (ConsoleLock) Console.Error.WriteLine(text); }
    private static string SafeText(string value) => value.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    private static void WriteJson(Stream output, Options o, List<Work> work, double seconds, bool cancelled, bool entries)
    {
        using var w = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        w.WriteStartObject();
        w.WriteString("tool", "SAZ-PKG"); w.WriteString("version", ToolVersion); w.WriteString("generated_utc", DateTimeOffset.UtcNow);
        w.WriteString("command", o.Command); w.WriteString("input", o.Input);
        if (o.Output is not null) w.WriteString("output", o.Output);
        w.WriteBoolean("success", !cancelled && work.All(x => x.Errors.Count == 0)); w.WriteBoolean("cancelled", cancelled);
        w.WriteNumber("archive_count", work.Count(x => x.Package is { Placeholder: false }));
        w.WriteNumber("placeholder_count", work.Count(x => x.Package?.Placeholder == true));
        w.WriteNumber("entry_count", work.Sum(x => x.Package?.Entries.Count ?? 0));
        w.WriteNumber("selected_count", work.Sum(x => x.Selected.Count));
        w.WriteNumber("selected_uncompressed_bytes", work.Sum(x => x.Selected.Sum(e => (long)e.Size)));
        w.WriteNumber("payload_md5_verified", work.Sum(x => x.Verified)); w.WriteNumber("bytes_verified", work.Sum(x => x.BytesVerified));
        w.WriteNumber("extracted", work.Sum(x => x.Extracted)); w.WriteNumber("existing_files_verified", work.Sum(x => x.Existing));
        w.WriteNumber("error_count", work.Sum(x => x.Errors.Count)); w.WriteNumber("seconds", seconds);
        w.WriteStartArray("include"); foreach (string p in o.Includes) w.WriteStringValue(p); w.WriteEndArray();
        w.WriteStartArray("exclude"); foreach (string p in o.Excludes) w.WriteStringValue(p); w.WriteEndArray();
        w.WriteStartArray("packages");
        foreach (Work x in work)
        {
            w.WriteStartObject(); w.WriteString("file", Path.GetFileName(x.Path)); w.WriteString("status", x.Status);
            if (x.Hash is not null) w.WriteString("sha256", x.Hash);
            if (x.Package is { } p)
            {
                w.WriteNumber("file_bytes", p.File.Length); w.WriteNumber("package_version", p.Version);
                w.WriteNumber("entry_count", p.Entries.Count); w.WriteNumber("selected_count", x.Selected.Count);
                w.WriteNumber("index_start", p.IndexStart); w.WriteNumber("index_bytes", p.IndexBytes); w.WriteNumber("data_base", p.DataBase);
                w.WriteNumber("payload_md5_verified", x.Verified); w.WriteNumber("extracted", x.Extracted); w.WriteNumber("existing_files_verified", x.Existing);
            }
            w.WriteStartArray("errors"); foreach (Failure error in x.Errors)
            {
                w.WriteStartObject(); if (error.Index is int index) w.WriteNumber("index", index);
                if (error.Name is not null) w.WriteString("name", error.Name);
                w.WriteString("message", error.Message); w.WriteEndObject();
            } w.WriteEndArray();
            if (entries)
            {
                w.WriteStartArray("entries");
                foreach (Entry e in x.Selected)
                {
                    w.WriteStartObject(); w.WriteNumber("index", e.Index); w.WriteString("name", e.Name); w.WriteNumber("flags", e.Flags);
                    w.WriteNumber("page", e.Page); w.WriteNumber("data_offset", e.DataOffset); w.WriteNumber("size", e.Size); w.WriteNumber("stored_size", e.StoredSize);
                    w.WriteNumber("chunk_size", e.ChunkSize); w.WriteNumber("digest_count", e.DigestCount); w.WriteString("md5", e.Md5Hex);
                    w.WriteBoolean("supported_payload", e.Supported); w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray(); w.WriteEndObject(); w.Flush();
    }
}

