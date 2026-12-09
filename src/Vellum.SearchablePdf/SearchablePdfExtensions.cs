using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.IO;
using Vellum.Models;

namespace Vellum.SearchablePdf;

/// <summary>
/// Searchable-PDF output for <see cref="IOcrEngine"/>, kept out of the core
/// <c>Ocr.Vellum</c> package so that package does not depend on PdfSharpCore
/// (and transitively SixLabors.ImageSharp). Reference <c>Ocr.Vellum.SearchablePdf</c>
/// only when you need this.
/// </summary>
public static class SearchablePdfExtensions
{
    /// <summary>
    /// OCR a PDF and write a searchable copy with an invisible text overlay.
    /// Scales OCR pixel coordinates to PDF point coordinates per page.
    /// Page numbers are 1-based; pass <paramref name="pages"/> to limit the overlay.
    /// </summary>
    /// <returns>The OCR result the overlay was built from.</returns>
    public static OcrResult OcrToSearchablePdf(
        this IOcrEngine engine, string inputPdf, string outputPdf, IEnumerable<int>? pages = null)
    {
        ArgumentNullException.ThrowIfNull(engine);

        // Run OCR through the engine's own configured rasterizer; the result carries
        // each page's pixel size (OcrPage.Width/Height) and per-word bounding boxes,
        // which is all the overlay needs.
        var result = engine.Ocr(inputPdf, pages);
        var byPageNumber = result.Pages.ToDictionary(p => p.PageNumber);

        using var pdf = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Modify);
        for (var i = 0; i < pdf.PageCount; i++)
        {
            var pageNumber = i + 1;
            if (!byPageNumber.TryGetValue(pageNumber, out var ocrPage)) continue;
            if (ocrPage.Width is not > 0 || ocrPage.Height is not > 0) continue;

            var pdfPage = pdf.Pages[i];
            var sx = (float)pdfPage.Width.Point / ocrPage.Width.Value;
            var sy = (float)pdfPage.Height.Point / ocrPage.Height.Value;
            OverlayPage(pdfPage, ocrPage, sx, sy);
        }

        pdf.Save(outputPdf);
        return result;
    }

    /// <summary>Async version of <see cref="OcrToSearchablePdf"/>.</summary>
    public static Task<OcrResult> OcrToSearchablePdfAsync(
        this IOcrEngine engine, string inputPdf, string outputPdf,
        IEnumerable<int>? pages = null, CancellationToken ct = default) =>
        Task.Run(() => engine.OcrToSearchablePdf(inputPdf, outputPdf, pages), ct);

    // Invisible text overlay: render every word with a fully transparent fill at its
    // scaled position (PdfSharpCore has no PDF render-mode 3 on an appended content stream).
    private static void OverlayPage(PdfPage pdfPage, OcrPage ocrPage, float sx, float sy)
    {
        using var gfx = XGraphics.FromPdfPage(pdfPage, XGraphicsPdfPageOptions.Append);
        var invisibleBrush = new XSolidBrush(XColor.FromArgb(0, 0, 0, 0));

        foreach (var block in ocrPage.Blocks)
        {
            foreach (var line in block.Lines)
            {
                foreach (var word in line.Words)
                {
                    var box = word.BoundingBox;
                    if (box is null || box.Width == 0 || string.IsNullOrEmpty(word.Text)) continue;

                    var x0 = box.X * sx;
                    var y1 = (box.Y + box.Height) * sy;
                    var fontSize = Math.Max(1.0, box.Height * sy * 0.8);

                    try
                    {
                        var font = new XFont("Arial", fontSize, XFontStyle.Regular);
                        var point = new XPoint(x0, y1 - (fontSize * 0.1));
                        gfx.DrawString(word.Text, font, invisibleBrush, point);
                    }
                    catch
                    {
                        // Font resolution / glyph issues shouldn't derail the whole overlay.
                    }
                }
            }
        }
    }
}
