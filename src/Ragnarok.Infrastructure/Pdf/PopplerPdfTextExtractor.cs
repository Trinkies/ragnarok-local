using System.Globalization;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;
using Ragnarok.Infrastructure.Processes;

namespace Ragnarok.Infrastructure.Pdf;

public sealed class PopplerOptions
{
    public const string SectionName = "Poppler";

    /// <summary>Directory containing pdftotext/pdftoppm. Empty = use PATH (Docker image, Linux).</summary>
    public string BinPath { get; set; } = string.Empty;

    /// <summary>Resolution for pages rendered for OCR. 300 dpi is the usual sweet spot for Tesseract.</summary>
    public int RenderDpi { get; set; } = 300;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>Uses Poppler's pdftotext for embedded text and pdftoppm to render pages for OCR.</summary>
public sealed class PopplerPdfTextExtractor(IProcessRunner runner, IOptions<PopplerOptions> options) : IPdfTextExtractor
{
    private readonly PopplerOptions _options = options.Value;

    public async Task<IReadOnlyList<string>> ExtractPagesAsync(string pdfPath, CancellationToken ct)
    {
        // -layout keeps column order; pages are separated by form feeds.
        var result = await runner.RunAsync(
            Tool("pdftotext"), ["-layout", "-enc", "UTF-8", pdfPath, "-"], _options.Timeout, ct);
        EnsureSuccess("pdftotext", result);
        return SplitPages(result.StandardOutput);
    }

    public async Task<string> RenderPageAsync(string pdfPath, int pageNumber, CancellationToken ct)
    {
        var prefix = Path.Combine(Path.GetTempPath(), $"ragnarok-{Guid.NewGuid():N}");
        var page = pageNumber.ToString(CultureInfo.InvariantCulture);
        var dpi = _options.RenderDpi.ToString(CultureInfo.InvariantCulture);

        var result = await runner.RunAsync(
            Tool("pdftoppm"),
            ["-f", page, "-l", page, "-r", dpi, "-gray", "-png", "-singlefile", pdfPath, prefix],
            _options.Timeout,
            ct);
        EnsureSuccess("pdftoppm", result);
        return prefix + ".png";
    }

    /// <summary>pdftotext ends every page with a form feed, so the last element is empty and dropped.</summary>
    internal static IReadOnlyList<string> SplitPages(string output)
    {
        var pages = output.Split('\f').ToList();
        if (pages.Count > 0 && string.IsNullOrWhiteSpace(pages[^1]))
        {
            pages.RemoveAt(pages.Count - 1);
        }

        return pages;
    }

    private string Tool(string name)
    {
        var executable = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return string.IsNullOrWhiteSpace(_options.BinPath) ? executable : Path.Combine(_options.BinPath, executable);
    }

    private static void EnsureSuccess(string tool, ProcessResult result)
    {
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"{tool} failed with exit code {result.ExitCode}: {result.StandardError.Trim()}");
        }
    }
}
