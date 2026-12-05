#nullable enable

using System;
using System.IO;

namespace UA_TTS_Client.Core.Models;

/// <summary>
/// Resolves the folder where audio files are written.
/// </summary>
/// <remarks>
/// There is no <c>Environment.SpecialFolder.Downloads</c> in .NET, so the
/// default is computed as <c>%USERPROFILE%\Downloads</c> and falls back to
/// the Personal folder when that directory does not exist.
/// </remarks>
public static class AudioOutputPath
{
    /// <summary>
    /// Returns the default audio output folder (the Downloads folder, or Personal as a fallback).
    /// </summary>
    /// <returns>The full path to the default folder.</returns>
    public static string GetDefault()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var downloads = Path.Combine(userProfile, "Downloads");
            if (Directory.Exists(downloads))
            {
                return downloads;
            }
        }

        var personal = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
        return string.IsNullOrWhiteSpace(personal)
            ? Directory.GetCurrentDirectory()
            : personal;
    }

    /// <summary>
    /// Resolves the effective audio output folder from the configured value.
    /// </summary>
    /// <param name="configured">Configured value, or <see langword="null"/>/empty for the default.</param>
    /// <returns>The full path to the folder.</returns>
    public static string Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return GetDefault();
        }

        return Path.GetFullPath(configured.Trim());
    }
}
