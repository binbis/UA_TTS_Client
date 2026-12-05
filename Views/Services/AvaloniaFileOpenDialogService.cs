#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using UA_TTS_Client.Core.Interfaces;

namespace UA_TTS_Client.Views.Services;

/// <summary>
/// System file open dialog based on Avalonia <see cref="IStorageProvider"/>.
/// </summary>
/// <remarks>
/// The only UI-specific service in the application: <c>Infrastructure</c> must not depend on
/// Avalonia, so the dialog lives in <c>Views</c>. Call only from the UI thread.
/// </remarks>
public sealed class AvaloniaFileOpenDialogService : IFileOpenDialogService
{
    /// <inheritdoc />
    public async Task<string?> PickOpenPathAsync(
        string fileNameFilter,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileNameFilter);
        cancellationToken.ThrowIfCancellationRequested();

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow?.StorageProvider is not { } storageProvider)
        {
            return null;
        }

        var options = new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [CreateFileType(fileNameFilter)]
        };

        var files = await storageProvider.OpenFilePickerAsync(options);
        if (files is null || files.Count == 0)
        {
            return null;
        }

        return files[0].TryGetLocalPath();
    }

    /// <summary>Creates a file type for the dialog filter.</summary>
    private static FilePickerFileType CreateFileType(string pattern)
    {
        var extension = pattern.TrimStart('*', '.');
        return extension switch
        {
            "pdf" => new FilePickerFileType("Документи PDF")
            {
                Patterns = ["*.pdf"],
                MimeTypes = ["application/pdf"]
            },
            _ => new FilePickerFileType(extension.ToUpperInvariant())
            {
                Patterns = [pattern]
            }
        };
    }
}
