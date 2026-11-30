using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;
using Ragnarok.Infrastructure.Processes;

namespace Ragnarok.Infrastructure.Ocr;

public sealed class OcrOptions
{
    public const string SectionName = "Ocr";

    public static readonly IReadOnlyList<string> DefaultEngines = ["PaddleOcr", "Tesseract"];

    /// <summary>
    /// Engines in fallback order. Known values: "PaddleOcr", "Tesseract". Empty = <see cref="DefaultEngines"/>.
    /// (No default items here: the configuration binder appends to pre-filled lists.)
    /// </summary>
    public IList<string> Engines { get; init; } = [];

    public Uri PaddleOcrUrl { get; set; } = new("http://localhost:8866");

    public string TesseractPath { get; set; } = "tesseract";

    /// <summary>Tesseract language packs, e.g. "deu+eng".</summary>
    public string TesseractLanguages { get; set; } = "deu+eng";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(3);
}

/// <summary>
/// Calls the PaddleOCR sidecar (services/paddleocr). PaddleOCR is markedly better than Tesseract
/// on photos, low-contrast scans and complex layouts, but needs Python, so it runs in its own container.
/// </summary>
public sealed class PaddleOcrEngine(HttpClient http) : IOcrEngine
{
    public string Name => "PaddleOCR";

    public async Task<string> RecognizeAsync(string imagePath, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        await using var file = File.OpenRead(imagePath);
        using var image = new StreamContent(file);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "file", Path.GetFileName(imagePath));

        using var response = await http.PostAsync("ocr", form, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<PaddleOcrResponse>(ct);
        return result?.Text ?? string.Empty;
    }

    private sealed record PaddleOcrResponse(string? Text);
}

/// <summary>Tesseract CLI. Lightweight fallback that is part of the web container.</summary>
public sealed class TesseractOcrEngine(IProcessRunner runner, IOptions<OcrOptions> options) : IOcrEngine
{
    private readonly OcrOptions _options = options.Value;

    public string Name => "Tesseract";

    public async Task<string> RecognizeAsync(string imagePath, CancellationToken ct)
    {
        // "stdout" as output base makes tesseract print the text instead of writing a file.
        var result = await runner.RunAsync(
            _options.TesseractPath,
            [imagePath, "stdout", "-l", _options.TesseractLanguages, "--psm", "3"],
            _options.Timeout,
            ct);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"tesseract failed with exit code {result.ExitCode}: {result.StandardError.Trim()}");
        }

        return result.StandardOutput;
    }
}
