// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark;
using SalPDF.Benchmark.Converters;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Gate;
using SalPDF.Benchmark.Readers;
using SalPDF.Benchmark.Report;
using SalPDF.Benchmark.Scoring;
using SalPDF.Benchmark.WordReview;
using SalPDF.Conversion;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;

// Regression-gate benchmark (CLAUDE.md §4). Paths default to the repository layout; see Usage below.
try
{
    return Cli.Run(args, Console.Out, Console.Error);
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(Cli.Usage);
    return 2;
}

internal sealed class UsageException(string message) : Exception(message);

internal static class Cli
{
    public const string Usage = """
        Usage: dotnet run --project tests/SalPDF.Benchmark -c Release -- <command> [options]

          --gate                     check-corpus + run + gate with the defaults (what CI runs)
          generate-corpus            write the synthetic public corpus   [--corpus DIR] [--per-category N]
          check-corpus               check meta.json / licences / goldens [--corpus DIR]
          run                        convert and score every document     [--corpus DIR] [--out DIR] [--format ir,...]
          gate                       compare results with the baseline    [--baseline F] [--results F] [--report F]
                                     [--base-baseline F] [--changelog F] [--label-approved]
                                     [--html F] [--render changed|all|none] [--outputs DIR] [--base-outputs DIR]
          ratchet                    raise the baseline: max(old, new)   [--baseline F] [--results F]
          score                      score one output file per metric     --doc category/doc-id --file F [--format F]
          word-review                PDF → Word, compared with its PDF   [--input PDF|DIR] [--out DIR] [--filter TEXT]
                                     [--layout flow,exact] [--draw PAGES] [--word yes|no]

        --corpus accepts a folder or 'public' (tests/corpus, default) / 'private' (tests/corpus-private). The baseline,
        CHANGELOG.md and weights.json default to the corpus folder (weights fall back to tests/corpus/weights.json).
        The gate writes report.md (scores and IDs only) and report.html with side-by-side renders of the changed documents
        (--render; renders/ next to it). --base-outputs is the outputs/ folder of a run of the base branch: it adds a
        "baseline" panel and the diff becomes baseline → now (without it: golden → now).
        word-review needs no golden files: an installed Microsoft Word draws the results without a window (a Word of its
        own, never the one in use). It writes artifacts/review/ronde-N/report.html; the default input is the private
        _quarantine folder.
        Exit codes: 0 ok, 1 gate failed, 2 usage error.
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0) throw new UsageException("No command.");
        var root = Toolchain.FindRepositoryRoot(AppContext.BaseDirectory);
        var options = Options.Parse(args.Skip(1));
        var corpus = options.Get("corpus") switch
        {
            null or "public" => Path.Combine(root, "tests", "corpus"),
            "private" => Path.Combine(root, "tests", "corpus-private"),
            var folder => Path.GetFullPath(folder),
        };
        var outDir = Path.GetFullPath(options.Get("out") ?? Path.Combine(root, "artifacts", "benchmark", Path.GetFileName(corpus)));
        var baseline = Path.GetFullPath(options.Get("baseline") ?? Path.Combine(corpus, "baseline.json"));
        var results = Path.GetFullPath(options.Get("results") ?? Path.Combine(outDir, "results.json"));
        var weightsPath = File.Exists(Path.Combine(corpus, "weights.json")) ? Path.Combine(corpus, "weights.json") : Path.Combine(root, "tests", "corpus", "weights.json");

        switch (args[0])
        {
            case "--gate":
                if (CheckCorpus(corpus, output, error) != 0) return 1;
                RunBenchmark(root, corpus, outDir, weightsPath, null, output);
                return RunGate(new GateArgs(baseline, results, Path.Combine(outDir, "report.md"), null, Path.Combine(corpus, "CHANGELOG.md"), false,
                    corpus, Path.Combine(outDir, "outputs"), null, "changed", Path.Combine(outDir, "report.html")), output);
            case "generate-corpus":
                var perCategory = int.Parse(options.Get("per-category") ?? "12", System.Globalization.CultureInfo.InvariantCulture);
                using (var engine = new MuPdfEngine())
                using (var measurer = engine.CreateEmpty())
                {
                    var generator = new CorpusGenerator(ScanGenerator.Measure(measurer));
                    var written = generator.Generate(corpus, perCategory);
                    var books = EbookGenerator.Generate(corpus, perCategory);
                    var scans = ScanGenerator.Generate(engine, generator, corpus, perCategory);
                    var pdfBooks = BookGenerator.Generate(ScanGenerator.Measure(measurer), corpus, perCategory);
                    output.WriteLine($"Wrote {written.Count + books.Count + scans.Count + pdfBooks.Count} documents to {corpus}");
                }
                return 0;
            case "score":
                var document = CorpusStore.List(corpus).SingleOrDefault(d => d.Id == options.Get("doc"))
                    ?? throw new UsageException($"No document '{options.Get("doc")}' in {corpus}.");
                var file = options.Get("file") ?? throw new UsageException("--file is required.");
                var format = options.Get("format") ?? Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
                foreach (var (metric, value) in Scorer.Score(CorpusStore.ReadGolden(document), OfficeReader.Read(file), MetricWeights.Load(weightsPath).For(format)))
                    output.WriteLine($"{metric,-10} {RegressionGate.F(value)}");
                return 0;
            case "check-corpus":
                return CheckCorpus(corpus, output, error);
            case "run":
                RunBenchmark(root, corpus, outDir, weightsPath, options.Get("format")?.Split(','), output);
                return 0;
            case "gate":
                var resultsDir = Path.GetDirectoryName(results)!;
                var report = Path.GetFullPath(options.Get("report") ?? Path.Combine(resultsDir, "report.md"));
                var render = options.Get("render") ?? "changed";
                if (render is not ("changed" or "all" or "none")) throw new UsageException($"--render must be changed, all or none, not '{render}'.");
                return RunGate(new GateArgs(baseline, results, report, options.Get("base-baseline"), options.Get("changelog") ?? Path.Combine(corpus, "CHANGELOG.md"),
                    options.Has("label-approved"), corpus, Path.GetFullPath(options.Get("outputs") ?? Path.Combine(resultsDir, "outputs")),
                    options.Get("base-outputs") is { } baseOutputs ? Path.GetFullPath(baseOutputs) : null, render,
                    Path.GetFullPath(options.Get("html") ?? Path.ChangeExtension(report, ".html"))), output);
            case "ratchet":
                var merged = Ratchet.Apply(File.Exists(baseline) ? ScoreSheet.Load(baseline) : new ScoreSheet(), ScoreSheet.Load(results));
                merged.Save(baseline);
                output.WriteLine($"Ratcheted {baseline}: {merged.Documents.Count} documents.");
                return 0;
            case "word-review":
                var layouts = (options.Get("layout") ?? "flow,exact").Split(',');
                if (!layouts.All(WordReviewReport.LayoutNames.ContainsKey)) throw new UsageException("--layout must be flow, exact or flow,exact.");
                using (var engine = new MuPdfEngine())
                    WordReviewCommand.Run(engine, new WordReviewOptions(
                        Path.GetFullPath(options.Get("input") ?? Path.Combine(root, "tests", "corpus-private", "_quarantine")),
                        Path.GetFullPath(options.Get("out") ?? Path.Combine(root, "artifacts", "review")))
                    {
                        Filter = options.Get("filter"),
                        Layouts = layouts,
                        MaxDrawn = int.Parse(options.Get("draw") ?? "30", System.Globalization.CultureInfo.InvariantCulture),
                        Print = options.Get("word") != "no",
                    }, output);
                return 0;
            default:
                throw new UsageException($"Unknown command '{args[0]}'.");
        }
    }

    private static int CheckCorpus(string corpus, TextWriter output, TextWriter error)
    {
        var problems = CorpusStore.Validate(corpus, privateCorpus: Path.GetFileName(corpus) == "corpus-private");
        foreach (var problem in problems) error.WriteLine(problem);
        output.WriteLine(problems.Count == 0 ? $"Corpus OK: {CorpusStore.List(corpus).Count} documents." : $"{problems.Count} corpus problem(s).");
        return problems.Count == 0 ? 0 : 1;
    }

    private static void RunBenchmark(string root, string corpus, string outDir, string weightsPath, IReadOnlyCollection<string>? formats, TextWriter output)
    {
        var weights = MetricWeights.Load(weightsPath);
        using var engine = new MuPdfEngine();
        IBenchConverter[] all =
        [
            new ExtractionConverter(engine),
            new OfficeConverter(engine, OfficeFormat.Word),
            new OfficeConverter(engine, OfficeFormat.Word, wordLayout: WordLayout.Flowing),
            new OfficeConverter(engine, OfficeFormat.PowerPoint),
            new OfficeConverter(engine, OfficeFormat.Excel),
            new OfficeConverter(engine, OfficeFormat.Excel, ExcelLayout.DataTables),
            new OfficeConverter(engine, OfficeFormat.Excel, ExcelLayout.SingleWorksheet),
            new TextExtractConverter(engine),
            new EbookPdfConverter(engine),
            new ScanPdfConverter(engine),
            new EpubConverter(engine),
        ];
        var converters = all.Where(c => weights.Formats.Contains(c.Format) && (formats is null || formats.Contains(c.Format))).ToList();
        var documents = CorpusStore.List(corpus);
        output.WriteLine($"Benchmark: {documents.Count} documents × {converters.Count} format(s) from {corpus}");
        if (Directory.Exists(Path.Combine(outDir, "outputs"))) Directory.Delete(Path.Combine(outDir, "outputs"), recursive: true);
        var sheet = new BenchmarkRunner(converters, weights).Run(documents, outDir, Toolchain.Describe(engine, root), output);
        sheet.Save(Path.Combine(outDir, "results.json"));
        output.WriteLine($"Results: {Path.Combine(outDir, "results.json")}");
    }

    private sealed record GateArgs(string Baseline, string Results, string Report, string? BaseBaseline, string Changelog, bool LabelApproved,
        string Corpus, string Outputs, string? BaseOutputs, string Render, string Html);

    private static int RunGate(GateArgs a, TextWriter output)
    {
        var results = ScoreSheet.Load(a.Results);
        var baseline = File.Exists(a.Baseline) ? ScoreSheet.Load(a.Baseline) : null;
        if (baseline is null) output.WriteLine($"No baseline at {a.Baseline}: every document is new; the post-merge ratchet creates it.");
        baseline ??= new ScoreSheet { Toolchain = results.Toolchain };

        var report = RegressionGate.Evaluate(baseline, results);
        IReadOnlyList<GateViolation> audit = [];
        if (a.BaseBaseline is not null && File.Exists(a.BaseBaseline))
            audit = BaselineAudit.Check(ScoreSheet.Load(a.BaseBaseline), baseline,
                File.Exists(a.Changelog) ? File.ReadAllText(a.Changelog) : "", a.LabelApproved);

        var markdown = GateReportWriter.Write(report, baseline, results, audit);
        Directory.CreateDirectory(Path.GetDirectoryName(a.Report)!);
        File.WriteAllText(a.Report, markdown);
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary) File.AppendAllText(summary, markdown);

        var htmlDir = Path.GetDirectoryName(a.Html)!;
        var (renders, note) = Render(a, report, results, htmlDir, output);
        var corpusName = Path.GetFileName(a.Corpus.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Directory.CreateDirectory(htmlDir);
        File.WriteAllText(a.Html, HtmlReportWriter.Write(report, baseline, results, audit,
            new HtmlReportOptions(corpusName, corpusName == "corpus-private", renders, note)));

        foreach (var violation in report.Violations.Concat(audit)) output.WriteLine(violation);
        var passed = report.Passed && audit.Count == 0;
        output.WriteLine(passed ? "Regression gate PASSED" : "Regression gate FAILED");
        output.WriteLine($"Report: {a.Report}");
        output.WriteLine($"HTML:   {a.Html} ({renders.Count} document × format render(s))");
        return passed ? 0 : 1;
    }

    /// <summary>Side-by-side renders for the HTML report; a missing native engine only skips them (the gate result stands).</summary>
    private static (IReadOnlyList<RenderSet> Renders, string? Note) Render(GateArgs a, GateReport report, ScoreSheet results, string htmlDir, TextWriter output)
    {
        var folder = Path.Combine(htmlDir, ReportRenderer.RendersFolder);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        if (a.Render == "none") return ([], "Renders were turned off (--render none).");
        var subjects = a.Render == "all"
            ? results.Documents.SelectMany(d => d.Value.Where(f => f.Value.ContainsKey(Metrics.Composite))
                .Select(f => new RenderSubject(d.Key, f.Key, report.Changes.FirstOrDefault(c => c.DocumentId == d.Key && c.Format == f.Key)?.Kind.ToString() ?? "")))
            : report.Changes.Where(c => c.Kind != ChangeKind.Unchanged).Select(c => new RenderSubject(c.DocumentId, c.Format, c.Kind.ToString()));
        var list = subjects.ToList();
        if (list.Count == 0) return ([], null);
        if (!MuPdfEngine.IsAvailable)
        {
            output.WriteLine("Renders skipped: native salpdf_mupdf library not found.");
            return ([], "Renders skipped: the native engine was not found on the machine that ran the gate.");
        }
        if (a.BaseOutputs is not null && !Directory.Exists(a.BaseOutputs))
            output.WriteLine($"No base-branch outputs at {a.BaseOutputs}; the diff is golden → now.");
        using var engine = new MuPdfEngine();
        var renders = new ReportRenderer(engine, htmlDir).Render(list, CorpusStore.List(a.Corpus), a.Outputs,
            a.BaseOutputs is not null && Directory.Exists(a.BaseOutputs) ? a.BaseOutputs : null);
        return (renders, null);
    }

    private sealed class Options
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);

        public static Options Parse(IEnumerable<string> args)
        {
            var options = new Options();
            using var e = args.GetEnumerator();
            while (e.MoveNext())
            {
                if (!e.Current.StartsWith("--", StringComparison.Ordinal)) throw new UsageException($"Unexpected argument '{e.Current}'.");
                var name = e.Current[2..];
                if (name == "label-approved") { options._values[name] = null; continue; }
                options._values[name] = e.MoveNext() ? e.Current : throw new UsageException($"--{name} needs a value.");
            }
            return options;
        }

        public string? Get(string name) => _values.GetValueOrDefault(name);

        public bool Has(string name) => _values.ContainsKey(name);
    }
}
