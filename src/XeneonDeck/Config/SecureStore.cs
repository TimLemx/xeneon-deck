using System.Security.Cryptography;
using System.Text;

namespace XeneonDeck.Config;

/// <summary>
/// Verschluesselt Geheimnisse (Tokens, Client Secrets) mit Windows-DPAPI: Nur dasselbe Windows-Konto
/// auf demselben PC kann sie wieder lesen. Verschluesselte Werte beginnen mit "dpapi:".
/// Unverschluesselte Werte (alte Dateien) werden unveraendert gelesen und beim naechsten Speichern verschluesselt.
/// </summary>
internal static class SecureStore
{
    public const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("XeneonDeck.v1");

    public static bool IsProtected(string? value) => value != null && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string plain)
    {
        if (plain.Length == 0 || IsProtected(plain)) return plain;
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(data);
    }

    /// <summary>Entschluesselt; bei Fehler (anderes Konto, kaputte Daten) null.</summary>
    public static string? Unprotect(string value)
    {
        if (!IsProtected(value)) return value;
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(value[Prefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception ex)
        {
            Log.Write("Verschluesselter Wert nicht lesbar (anderes Windows-Konto?): " + ex.Message);
            return null;
        }
    }

    /// <summary>Datei lesen, die mit <see cref="WriteFile"/> geschrieben wurde (oder alte Klartext-Datei).</summary>
    public static string? ReadFile(string path) => File.Exists(path) ? Unprotect(File.ReadAllText(path).Trim()) : null;

    /// <summary>Ganze Datei verschluesselt schreiben (atomar ueber eine .tmp-Datei).</summary>
    public static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Protect(text));
        File.Move(tmp, path, true);
    }
}
