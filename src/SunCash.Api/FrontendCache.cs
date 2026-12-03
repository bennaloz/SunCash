using System.Text.RegularExpressions;

namespace SunCash.Api;

/// <summary>
/// Intestazioni di cache dei file del frontend. <c>index.html</c> si rivalida sempre (<c>no-cache</c>),
/// così dopo un deploy il browser carica subito i file nuovi; i file che Angular nomina con
/// l'impronta del contenuto (<c>main-AB12CD34.js</c>) non cambiano mai e si tengono un anno.
/// </summary>
public static partial class FrontendCache
{
    /// <summary>Imposta <c>Cache-Control</c> secondo il nome del file servito.</summary>
    public static void Apply(string fileName, HttpResponse response)
    {
        if (fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            response.Headers.CacheControl = "no-cache";
        else if (Fingerprinted().IsMatch(fileName))
            response.Headers.CacheControl = "public, max-age=31536000, immutable";
    }

    [GeneratedRegex(@"-[A-Z0-9]{8}\.(js|css)$")]
    private static partial Regex Fingerprinted();
}
