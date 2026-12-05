#nullable enable

namespace UA_TTS_Client.Core.Models;

/// <summary>
/// Text extracted from a document file together with the PDF page count.
/// </summary>
/// <param name="Text">Extracted text (the requested page range for PDF).</param>
/// <param name="TotalPages">Total number of pages in the PDF, or <see langword="null"/> for other formats.</param>
public sealed record ParsedFileText(string Text, int? TotalPages);
