using System.Globalization;
using System.Text;

namespace Orchestrator.Runner.Workspace;

/// <summary>
/// Letras sem acentos, para nomes de branches, ficheiros e pastas. Não usa o Normalize: em Linux o runner corre sem a
/// biblioteca ICU, que pode não estar instalada, e aí o Normalize não separa os acentos.
/// </summary>
public static class PlainText
{
    private static readonly Dictionary<char, char> Letters = new (char Plain, string Accented)[]
    {
        ('a', "àáâãäåāăą"), ('c', "çćĉċč"), ('d', "ď"), ('e', "èéêëēĕėęě"), ('g', "ĝğġģ"), ('h', "ĥ"), ('i', "ìíîïĩīĭį"), ('j', "ĵ"), ('k', "ķ"),
        ('l', "ĺļľ"), ('n', "ñńņň"), ('o', "òóôõöōŏő"), ('r', "ŕŗř"), ('s', "śŝşšș"), ('t', "ţťț"), ('u', "ùúûüũūŭůűų"), ('w', "ŵ"), ('y', "ýÿŷ"), ('z', "źżž"),
    }.SelectMany(l => l.Accented.Select(accented => (accented, l.Plain))).ToDictionary();

    /// <summary>Em minúsculas e sem acentos. Outros caracteres ficam como estão.</summary>
    public static string Simplify(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
            // Um acento que venha separado da letra, como nos nomes de ficheiros do macOS.
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) result.Append(Letters.GetValueOrDefault(c, c));
        return result.ToString();
    }
}
