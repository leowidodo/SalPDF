// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;

namespace SalPDF.Conversion;

/// <summary>
/// Conversion rules that can be switched per document category (CLAUDE.md §4 rule 7, plan §9.2). The switches live in the
/// embedded <c>Rules/rules.json</c>: profile <c>default</c> is what the application uses, and a category profile (the
/// benchmark's <c>invoice</c>, <c>table</c>, ...) overrides only the switches it names. A new rule starts disabled and is
/// enabled per category once the regression gate shows that category improving and no other getting worse.
/// </summary>
public sealed record ConversionRules
{
    /// <summary>Word: thin table borders and rules survive erasing the text next to them, and no white text box covers them.</summary>
    public bool WordKeepRuleLines { get; init; }

    /// <summary>Word: logos, icons and pictures away from text become separate, selectable pictures.</summary>
    public bool WordSeparateGraphics { get; init; }

    /// <summary>Word: thin lines of the page background are made at least two pixels wide and solid, so Word's scaled-down
    /// display does not turn them faint or broken.</summary>
    public bool WordSolidHairlines { get; init; }

    /// <summary>Word forms: text is erased from the background including descenders (no stray marks under the editable
    /// text), and the form's lines are kept whole.</summary>
    public bool WordFormCleanText { get; init; }

    /// <summary>Word forms: pictures away from the text (a letterhead logo) become separate pictures.</summary>
    public bool WordFormSeparateGraphics { get; init; }

    /// <summary>Word: a separate picture holding several things split by a blank gap (logo beside a name) is cut into one
    /// picture per thing.</summary>
    public bool WordSplitPictures { get; init; }

    /// <summary>Word: every text line fits in its text box (Word hides a line that is taller than its box), and a font name
    /// without a letter (a PDF alias such as "5") becomes Arial.</summary>
    public bool WordTextFits { get; init; }

    /// <summary>Word: a picture covering the page (a background photo) stays in the page background without swallowing the
    /// logos, icons and drawings on top of it, so those still become separate pictures.</summary>
    public bool WordPageBackdrop { get; init; }

    /// <summary>Word: removing text and pictures from the page background takes only their pixels and fills them in from
    /// around them, instead of erasing rectangles with one colour (white blocks on banners, arrows and photos).</summary>
    public bool WordInkErase { get; init; }

    /// <summary>Word: text in the bottom 5.5 % of the page is kept as editable text; 0.28 left it out as a footer, which
    /// lost the content at the bottom of slides.</summary>
    public bool WordBottomText { get; init; }

    /// <summary>Word: text boxes and tables follow the PDF's reading order (the order it writes its text) instead of
    /// strictly top to bottom.</summary>
    public bool WordReadingOrder { get; init; }

    /// <summary>Word, scanned pages (OCR): words are put in lines by their baseline (descenders no longer split a line),
    /// marks that are not text (bullets, icons, signatures) stay in the page background instead of being typed as
    /// letters, and only the text's own ink is erased from the background, so the marks next to it stay.</summary>
    public bool WordScanText { get; init; }

    /// <summary>Word: the letters of text boxes and cells stand exactly where they stand in the PDF.</summary>
    public bool WordBaselines { get; init; }

    /// <summary>Word: words start where they start in the PDF (justified lines, sizes Word rounds).</summary>
    public bool WordTrueWidths { get; init; }

    /// <summary>Word: a table keeps the colours of its lines and cells, the weight of its text and the height of its rows.</summary>
    public bool WordTableLook { get; init; }

    /// <summary>Word: signs of Wingdings and Symbol stay signs of that font.</summary>
    public bool WordSymbols { get; init; }

    /// <summary>Flowing Word: text keeps the room it has in the PDF (cells, lines), so nothing wraps or grows.</summary>
    public bool WordFlowTextFits { get; init; }

    /// <summary>Flowing Word: a picture beside or behind other content floats at its place.</summary>
    public bool WordFlowPictures { get; init; }

    /// <summary>Flowing Word: what returns at the top or bottom of the pages is the header or footer, with live page numbers.</summary>
    public bool WordFlowHeaders { get; init; }

    /// <summary>Flowing Word: a paragraph cut by the end of a page goes on as one paragraph.</summary>
    public bool WordFlowPages { get; init; }

    /// <summary>Flowing Word: successive lines whose pieces stand in the same columns become a table without vertical lines.</summary>
    public bool WordFlowTables { get; init; }

    /// <summary>Flowing Word: bullets, and numbers or letters that count on, become Word lists.</summary>
    public bool WordFlowLists { get; init; }

    /// <summary>Flowing Word: small paragraphs at the foot of a page that start with a number raised in the text become footnotes.</summary>
    public bool WordFlowNotes { get; init; }

    /// <summary>Flowing Word: links of the PDF stay links: to the web, and to bookmarks at their places in the document.</summary>
    public bool WordFlowLinks { get; init; }

    /// <summary>Flowing Word: a word cut at the end of a line gets a soft hyphen, which shows only where Word ends the line there too.</summary>
    public bool WordFlowHyphens { get; init; }

    /// <summary>Flowing Word: underlined words are underlined text, and raised or lowered words stand as high as in the PDF.</summary>
    public bool WordFlowDecoration { get; init; }

    /// <summary>Excel: the look of the page (colours, lines, shapes, photos) without its text becomes pictures under the
    /// editable text, cut around the tables so their cells stay free to click.</summary>
    public bool ExcelPageBackground { get; init; }

    /// <summary>Excel, one worksheet: a document that is not a recognised data table keeps every page's layout, one page
    /// below the other, instead of becoming a plain list of its text. Since 0.29 the product writes one worksheet as a
    /// table (<see cref="ExcelLayout.SingleWorksheet"/>), so the rule only acts on the exact-layout writer.</summary>
    public bool ExcelStackedPages { get; init; }

    /// <summary>Every rule off: the conversion as ported from 0.28.</summary>
    public static ConversionRules None { get; } = new();

    /// <summary>The <c>version</c> of rules.json, recorded in the benchmark toolchain.</summary>
    public static int Version => File.Value.Version;

    /// <summary>The <c>default</c> profile: what the application converts with.</summary>
    public static ConversionRules Default => For(null);

    /// <summary>The profile of a document category; an unknown or <c>null</c> category gets the default profile.</summary>
    public static ConversionRules For(string? category)
    {
        var rules = File.Value;
        var result = rules.Profiles["default"];
        return category is not null && rules.Overrides.TryGetValue(category, out var apply) ? apply(result) : result;
    }

    private static readonly Lazy<RulesFile> File = new(Load);

    internal sealed record RulesFile(int Version, Dictionary<string, ConversionRules> Profiles,
        Dictionary<string, Func<ConversionRules, ConversionRules>> Overrides);

    private static RulesFile Load()
    {
        using var stream = typeof(ConversionRules).Assembly.GetManifestResourceStream("SalPDF.Conversion.Rules.rules.json")
            ?? throw new InvalidOperationException("rules.json is not embedded.");
        return Parse(stream);
    }

    /// <summary>Reads a rules file; unknown switch names are an error so a typo can never silently leave a rule off.</summary>
    internal static RulesFile Parse(Stream json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var version = root.GetProperty("version").GetInt32();
        var profiles = root.GetProperty("profiles");
        var defaults = Apply(None, profiles.GetProperty("default"));
        var overrides = new Dictionary<string, Func<ConversionRules, ConversionRules>>(StringComparer.Ordinal);
        foreach (var profile in profiles.EnumerateObject())
        {
            if (profile.NameEquals("default")) continue;
            var element = profile.Value.Clone();
            overrides[profile.Name] = baseRules => Apply(baseRules, element);
        }
        return new RulesFile(version, new(StringComparer.Ordinal) { ["default"] = defaults }, overrides);
    }

    private static ConversionRules Apply(ConversionRules rules, JsonElement profile)
    {
        foreach (var rule in profile.EnumerateObject())
        {
            var on = rule.Value.GetBoolean();
            rules = rule.Name switch
            {
                nameof(WordKeepRuleLines) => rules with { WordKeepRuleLines = on },
                nameof(WordSeparateGraphics) => rules with { WordSeparateGraphics = on },
                nameof(WordSolidHairlines) => rules with { WordSolidHairlines = on },
                nameof(WordFormCleanText) => rules with { WordFormCleanText = on },
                nameof(WordFormSeparateGraphics) => rules with { WordFormSeparateGraphics = on },
                nameof(WordSplitPictures) => rules with { WordSplitPictures = on },
                nameof(WordTextFits) => rules with { WordTextFits = on },
                nameof(WordPageBackdrop) => rules with { WordPageBackdrop = on },
                nameof(WordInkErase) => rules with { WordInkErase = on },
                nameof(WordBottomText) => rules with { WordBottomText = on },
                nameof(WordReadingOrder) => rules with { WordReadingOrder = on },
                nameof(WordScanText) => rules with { WordScanText = on },
                nameof(WordBaselines) => rules with { WordBaselines = on },
                nameof(WordTrueWidths) => rules with { WordTrueWidths = on },
                nameof(WordTableLook) => rules with { WordTableLook = on },
                nameof(WordSymbols) => rules with { WordSymbols = on },
                nameof(WordFlowTextFits) => rules with { WordFlowTextFits = on },
                nameof(WordFlowHeaders) => rules with { WordFlowHeaders = on },
                nameof(WordFlowTables) => rules with { WordFlowTables = on },
                nameof(WordFlowLists) => rules with { WordFlowLists = on },
                nameof(WordFlowNotes) => rules with { WordFlowNotes = on },
                nameof(WordFlowLinks) => rules with { WordFlowLinks = on },
                nameof(WordFlowHyphens) => rules with { WordFlowHyphens = on },
                nameof(WordFlowDecoration) => rules with { WordFlowDecoration = on },
                nameof(WordFlowPages) => rules with { WordFlowPages = on },
                nameof(WordFlowPictures) => rules with { WordFlowPictures = on },
                nameof(ExcelPageBackground) => rules with { ExcelPageBackground = on },
                nameof(ExcelStackedPages) => rules with { ExcelStackedPages = on },
                _ => throw new FormatException($"rules.json: unknown rule '{rule.Name}'."),
            };
        }
        return rules;
    }
}
