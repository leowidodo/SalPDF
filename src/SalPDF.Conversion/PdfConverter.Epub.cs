// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Epub;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Conversion.Exact.Support;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using PageReference = SalPDF.Core.Editing.PageReference;

namespace SalPDF.Conversion;

public static partial class PdfConverter
{
    /// <summary>Height of the cover in pixels, as e-book shops ask for.</summary>
    private const int CoverHeight = 1600;

    /// <summary>
    /// PDF → EPUB: the pages (as shown: edits, order, rotations) as a book whose text flows on any screen, with chapters,
    /// a table of contents, pictures, tables, links and footnotes; headers, footers and page numbers stay behind. Pages
    /// without text are read with <paramref name="ocr"/>, or become a picture without it. The file is written to a
    /// temporary name and moved into place.
    /// </summary>
    public static async Task<EpubSummary> ConvertToEpubAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string destination,
        EpubOptions options, OcrOptions? ocr = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Title);
        EpubSummary? summary = null;
        await WithSnapshotAsync(engine, pages, progress, cancellationToken, (snapshot, files, renderer, pageStarted) =>
        {
            var folder = Directory.CreateTempSubdirectory("salpdf-epub-").FullName;
            try
            {
                var reader = ocr is null ? null : new EngineOcrService(engine, ocr, cancellationToken);
                var service = new PdfExcelConversionService(files, renderer, reader) { PageStarted = pageStarted, OcrScansOnly = true, ListDrawings = true };
                var path = snapshot[0].SourcePath;
                var (outline, links) = Places(engine, pages, cancellationToken);
                using var document = engine.Open(path);
                var bookReader = new BookReader(document, folder, options.Pictures);
                var read = new List<BookPage>(pages.Count);
                foreach (var layout in service.EnumerateForBook(path))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    read.Add(bookReader.Read(layout, read.Count, links[read.Count]));
                }
                var recognized = read.Count(page => page.Recognized);
                var cover = options.Cover ? Cover(document, folder) : null;
                // A first page that is a picture is the cover; it need not come twice.
                if (cover is not null && read.Count > 1 && IsCoverPage(read[0])) read[0].Blocks.Clear();

                var language = options.Language ?? BookText.DetectLanguage(read.SelectMany(page => BookBuilder.Paragraphs(page.Blocks))
                    .SelectMany(paragraph => paragraph.Words).Select(word => word.Text));
                var book = BookBuilder.Build(read, outline, options.Title.Trim());
                cancellationToken.ThrowIfCancellationRequested();
                var writer = new EpubWriter(book, options with { Title = options.Title.Trim() }, language, cover);
                WriteSafely(destination, writer.Write);
                summary = new EpubSummary(read.Count, recognized, book.Chapters.Count, writer.Pictures, writer.Tables, book.Chapters.Sum(chapter => chapter.Notes.Count));
                return [destination];
            }
            finally
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }).ConfigureAwait(false);
        return summary!;
    }

    private static void WriteSafely(string destination, Action<Stream> write)
    {
        var full = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) write(stream);
            File.Move(temporary, full, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string Cover(IPdfDocument document, string folder)
    {
        var size = document.GetPageSize(0);
        var picture = document.Render(0, Math.Clamp(72.0 * CoverHeight / Math.Max(1, size.Height), 36, 400));
        var jpeg = document.EncodeJpeg(picture, 88);
        var png = PngEncoder.EncodeOpaque(new RenderedPage(picture.Pixels, picture.Width, picture.Height, picture.Stride), 0);
        var path = Path.Combine(folder, png.Length <= jpeg.Length ? "cover.png" : "cover.jpg");
        File.WriteAllBytes(path, png.Length <= jpeg.Length ? png : jpeg);
        return path;
    }

    private static bool IsCoverPage(BookPage page)
    {
        var words = BookBuilder.Paragraphs(page.Blocks).Sum(paragraph => paragraph.Words.Count());
        var pictures = page.Blocks.OfType<BookPicture>().ToList();
        return words == 0 ? pictures.Count > 0 || page.Scan
            : words < 40 && (page.Scan || pictures.Any(picture => picture.Share > 0.7 && picture.Bottom - picture.Top > 0.5 * page.Height));
    }

    /// <summary>The bookmarks and links of the files the pages come from, as places among the pages converted.</summary>
    private static (List<BookOutlineEntry> Outline, List<BookLink>[] Links) Places(IPdfEngine engine, IReadOnlyList<PageReference> pages, CancellationToken cancellationToken)
    {
        var outline = new List<BookOutlineEntry>();
        var links = pages.Select(_ => new List<BookLink>()).ToArray();
        foreach (var group in pages.Select((page, index) => (Page: page, Index: index)).GroupBy(entry => entry.Page.Source))
        {
            using var source = engine.Open(group.Key);
            var first = new Dictionary<int, (int Index, bool Turned)>();
            foreach (var (page, index) in group) first.TryAdd(page.SourcePageIndex, (index, page.Rotation != 0));
            foreach (var item in source.GetOutline())
                if (Place(item.PageIndex, item.Y) is { } place && !string.IsNullOrWhiteSpace(item.Title))
                    outline.Add(new BookOutlineEntry(item.Title.Trim(), item.Level, place));
            foreach (var (page, index) in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var size = source.GetPageSize(page.SourcePageIndex);
                foreach (var link in source.GetLinks(page.SourcePageIndex))
                {
                    var uri = link.IsExternal ? SafeAddress(link.Uri) : null;
                    var place = link.IsExternal ? null : Place(link.PageIndex, link.Y);
                    if (uri is null && place is null) continue;
                    double x = link.Bounds.X / size.Width, y = link.Bounds.Y / size.Height, w = link.Bounds.Width / size.Width, h = link.Bounds.Height / size.Height;
                    (x, y, w, h) = page.Rotation switch
                    {
                        90 => (1 - y - h, x, h, w),
                        180 => (1 - x - w, 1 - y - h, w, h),
                        270 => (y, 1 - x - w, h, w),
                        _ => (x, y, w, h),
                    };
                    links[index].Add(new BookLink(x, y, w, h, uri, place));
                }
            }

            BookPlace? Place(int pageIndex, double y) => first.TryGetValue(pageIndex, out var at)
                ? new BookPlace(at.Index, at.Turned || !double.IsFinite(y) ? 0 : Math.Max(0, y)) : null;
        }
        return (outline, links);
    }

    /// <summary>Web, mail and telephone addresses only: a link to a file or a script has no place in a book.</summary>
    private static string? SafeAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "tel" ? uri.AbsoluteUri : null;
}
