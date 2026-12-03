// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

// SPIKE-001 gate 4 (performance) and gate 5 (stability) harness.
//   dotnet run -c Release --project spike/SalPDF.Engine.Bench -- perf  <engine> [outDir]
//   dotnet run -c Release --project spike/SalPDF.Engine.Bench -- fuzz  <engine> [outDir]
//   (internal) worker <engine> <file>

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SalPDF.Engine;
using SalPDF.Engine.Bench;
using SalPDF.Engine.Spike.Tests;

var mode = args.ElementAtOrDefault(0) ?? "perf";
var engineName = args.ElementAtOrDefault(1) ?? "pdfium";
var outDir = Path.GetFullPath(args.ElementAtOrDefault(2) ?? Path.Combine("artifacts", "spike-bench"));

return mode switch
{
    "perf" => Perf(),
    "fuzz" => Fuzz(),
    "worker" => Worker(args[2]),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: perf|fuzz <pdfium|mupdf> [outDir]");
    return 2;
}

IPdfEngine CreateEngine() => EngineFactory.Create(engineName);

int Perf()
{
    var fixtures = Path.Combine(outDir, "fixtures");
    Directory.CreateDirectory(fixtures);
    var files = Fixtures.Generate(fixtures);
    using var engine = CreateEngine();
    var results = new Dictionary<string, double>();
    var report = new StringBuilder();
    report.AppendLine(CultureInfo.InvariantCulture, $"# SPIKE-001 gate 4 — {engine.Name} {engine.Version}");
    report.AppendLine(CultureInfo.InvariantCulture, $"OS: {Environment.OSVersion} · {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} · CPUs: {Environment.ProcessorCount} · .NET {Environment.Version}");
    report.AppendLine();
    report.AppendLine("| Fixture | Open (ms, median) | First render 150 DPI (ms, median) |");
    report.AppendLine("|---|---:|---:|");

    foreach (var (name, path) in files)
    {
        Progress($"open/render {name}");
        // Warm-up, then 5 measured trials (same method as the SalPDF 0.28 audit baseline).
        using (var warm = engine.Open(path)) warm.Render(0, 150);
        var open = new List<double>();
        var render = new List<double>();
        for (var trial = 0; trial < 5; trial++)
        {
            var sw = Stopwatch.StartNew();
            using var doc = engine.Open(path);
            _ = doc.PageCount;
            open.Add(sw.Elapsed.TotalMilliseconds);
            sw.Restart();
            doc.Render(0, 150);
            render.Add(sw.Elapsed.TotalMilliseconds);
        }
        results[$"open.{name}"] = Median(open);
        results[$"render150.{name}"] = Median(render);
        report.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {Median(open):0.00} | {Median(render):0.00} |");
    }

    // Structured text throughput, single thread, 60-page text document.
    Progress("structured text");
    using (var doc = engine.Open(files["text-60"]))
    {
        for (var i = 0; i < 5; i++) doc.ExtractText(i);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < doc.PageCount; i++) doc.ExtractText(i);
        results["text.pagesPerSecond"] = doc.PageCount / sw.Elapsed.TotalSeconds;
    }

    // Parallel scaling: render all 60 pages at 72 DPI with 1 thread vs 4 threads (one handle per thread).
    double RenderAll(int threads)
    {
        var sw = Stopwatch.StartNew();
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, worker =>
        {
            using var doc = engine.Open(files["text-60"]);
            for (var i = worker; i < doc.PageCount; i += threads) doc.Render(i, 72);
        });
        return sw.Elapsed.TotalMilliseconds;
    }
    Progress("parallel 1 thread");
    RenderAll(1);
    var single = Median(Enumerable.Range(0, 3).Select(_ => RenderAll(1)).ToList());
    Progress("parallel 4 threads");
    var quad = Median(Enumerable.Range(0, 3).Select(_ => RenderAll(4)).ToList());
    results["parallel.speedup4"] = single / quad;

    Progress("memory");
    // Memory: render 600 pages sequentially, 10 repetitions; growth above steady state after the first pass.
    using (var process = Process.GetCurrentProcess())
    {
        long Snapshot() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); process.Refresh(); return process.WorkingSet64; }
        void Pass() { using var doc = engine.Open(files["text-600"]); for (var i = 0; i < doc.PageCount; i++) doc.Render(i, 72); }
        Pass();
        var steady = Snapshot();
        var peak = steady;
        for (var r = 0; r < 10; r++) { Pass(); peak = Math.Max(peak, Snapshot()); }
        results["memory.growthMB"] = (peak - steady) / 1024.0 / 1024.0;
    }

    report.AppendLine();
    report.AppendLine("| Metric | Value | Gate |");
    report.AppendLine("|---|---:|---|");
    report.AppendLine(CultureInfo.InvariantCulture, $"| Open 600 pages (ms) | {results["open.text-600"]:0.00} | ≤ 200 |");
    report.AppendLine(CultureInfo.InvariantCulture, $"| First render A4 text 150 DPI (ms) | {results["render150.text-60"]:0.00} | ≤ 100 |");
    report.AppendLine(CultureInfo.InvariantCulture, $"| Structured text (pages/s) | {results["text.pagesPerSecond"]:0.0} | ≥ 50 |");
    report.AppendLine(CultureInfo.InvariantCulture, $"| Parallel speed-up, 4 threads | {results["parallel.speedup4"]:0.00}× | ≥ 2.5× |");
    report.AppendLine(CultureInfo.InvariantCulture, $"| Memory growth over 10×600 renders (MB) | {results["memory.growthMB"]:0.0} | ≤ 150 |");

    Directory.CreateDirectory(outDir);
    File.WriteAllText(Path.Combine(outDir, $"perf-{engine.Name}.md"), report.ToString());
    File.WriteAllText(Path.Combine(outDir, $"perf-{engine.Name}.json"),
        JsonSerializer.Serialize(new { engine = engine.Name, version = engine.Version, os = Environment.OSVersion.ToString(),
            arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(), results },
            new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(report);
    return 0;
}

int Fuzz()
{
    var dir = Path.Combine(outDir, "fuzz");
    Directory.CreateDirectory(dir);
    var seed = new SyntheticPdf();
    for (var p = 0; p < 3; p++)
        seed.AddPage(300, 400).Text($"Fuzz page {p}", 30, 50).Rect(20, 80, 100, 60, new PdfColor(10, 120, 200))
            .Image(150, 100, 100, 100, 32, 32).Line(20, 300, 280, 300);
    var bytes = seed.Build();
    var random = new Random(20261203); // deterministic corpus
    var outcomes = new Dictionary<string, int>();
    var exe = Environment.ProcessPath!;
    var dll = typeof(EngineFactory).Assembly.Location;
    for (var i = 0; i < 50; i++)
    {
        var mutated = (byte[])bytes.Clone();
        switch (i % 5)
        {
            case 0: Array.Resize(ref mutated, random.Next(16, mutated.Length)); break;                          // truncation
            case 1: for (var k = 0; k < 40; k++) mutated[random.Next(mutated.Length)] = (byte)random.Next(256); break; // byte flips
            case 2: random.NextBytes(mutated.AsSpan(random.Next(mutated.Length / 2), 256)); break;              // garbage block
            case 3: mutated = [.. mutated.Take(mutated.Length / 2), .. mutated.Take(mutated.Length / 2)]; break; // duplicated half
            default:
                var text = Encoding.Latin1.GetString(mutated)
                    .Replace("/Length", "/Length 999999 /X", StringComparison.Ordinal)
                    .Replace("/Count 3", $"/Count {random.Next(-5, 100000)}", StringComparison.Ordinal);
                mutated = Encoding.Latin1.GetBytes(text); break;                                                  // lying dictionaries
        }
        var file = Path.Combine(dir, $"fuzz-{i:00}.pdf");
        File.WriteAllBytes(file, mutated);
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(dll);
        foreach (var a in new[] { "worker", engineName, file }) start.ArgumentList.Add(a);
        Console.Error.WriteLine($"[fuzz] {Path.GetFileName(file)} start");
        using var worker = Process.Start(start)!;
        // Read both pipes asynchronously: a blocking ReadToEnd would wait forever on a hung worker and defeat the timeout.
        var stdout = worker.StandardOutput.ReadToEndAsync();
        var stderr = worker.StandardError.ReadToEndAsync();
        var exited = worker.WaitForExit(30_000);
        if (!exited)
        {
            worker.Kill(entireProcessTree: true);
            worker.WaitForExit();
        }
        var output = stdout.Wait(5_000) ? stdout.Result.Trim() : "";
        var errors = stderr.Wait(5_000) ? stderr.Result.Trim() : "";
        var outcome = !exited ? "timeout" : worker.ExitCode switch { 0 => "ok", 3 => "managed-error", _ => $"CRASH(exit {worker.ExitCode})" };
        outcomes[outcome] = outcomes.GetValueOrDefault(outcome) + 1;
        Console.WriteLine($"{Path.GetFileName(file)}: {outcome} {output}" +
                          (outcome is "ok" or "managed-error" || errors.Length == 0 ? "" : $" | stderr: {errors.Split('\n')[0]}"));
    }
    var summary = string.Join(", ", outcomes.OrderBy(o => o.Key).Select(o => $"{o.Key}={o.Value}"));
    File.WriteAllText(Path.Combine(outDir, $"fuzz-{engineName}.md"),
        $"# SPIKE-001 gate 5 — {engineName}\n\n50 mutated PDFs, one worker process each: {summary}\n\nGate: no CRASH, no timeout.\n");
    Console.WriteLine(summary);
    return outcomes.Keys.Any(k => k.StartsWith("CRASH", StringComparison.Ordinal) || k == "timeout") ? 1 : 0;
}

int Worker(string file)
{
    try
    {
        using var engine = CreateEngine();
        using var doc = engine.Open(file);
        var pages = Math.Min(doc.PageCount, 5);
        for (var i = 0; i < pages; i++) { doc.Render(i, 36); doc.ExtractText(i); }
        Console.WriteLine($"pages={doc.PageCount}");
        return 0;
    }
#pragma warning disable CA1031 // The worker must classify every managed failure.
    catch (Exception ex)
#pragma warning restore CA1031
    {
        Console.WriteLine($"{ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
        return 3;
    }
}

// Progress on stderr (unbuffered) so a CI timeout shows the stage that hung.
static void Progress(string stage) => Console.Error.WriteLine($"[perf] {DateTime.UtcNow:HH:mm:ss} {stage}");

static double Median(List<double> values)
{
    values.Sort();
    return values.Count % 2 == 1 ? values[values.Count / 2] : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
}

internal static class Fixtures
{
    /// <summary>Same shapes as the SalPDF 0.28 audit baseline: small, 60 pages, 600 pages, image-heavy, image-only.</summary>
    public static Dictionary<string, string> Generate(string dir)
    {
        string Save(string name, SyntheticPdf pdf) => pdf.Save(Path.Combine(dir, name + ".pdf"));
        var result = new Dictionary<string, string>();

        var small = new SyntheticPdf();
        small.AddPage().Text("Small document", 72, 100, 18);
        result["small"] = Save("small", small);

        foreach (var count in new[] { 60, 600 })
        {
            var pdf = new SyntheticPdf();
            for (var p = 0; p < count; p++)
            {
                var page = pdf.AddPage();
                for (var line = 0; line < 45; line++)
                    page.Text($"Page {p + 1} line {line + 1}: Lorem ipsum dolor sit amet, consectetur adipiscing elit.", 56, 70 + line * 16, 10, bold: line == 0);
                page.Line(56, 60, 539, 60);
            }
            result[$"text-{count}"] = Save($"text-{count}", pdf);
        }

        var heavy = new SyntheticPdf();
        for (var p = 0; p < 10; p++)
            heavy.AddPage().Text($"Image page {p}", 56, 60).Image(56, 80, 480, 360, 1200, 900).Image(56, 460, 480, 300, 1200, 750);
        result["image-heavy"] = Save("image-heavy", heavy);

        var scan = new SyntheticPdf();
        for (var p = 0; p < 10; p++) scan.AddPage().Image(0, 0, 595, 842, 2480, 3508); // A4 at 300 DPI
        result["image-only"] = Save("image-only", scan);
        return result;
    }
}
