namespace Shifter.Api.Pages;

/// <summary>The shell every page a stranger opens is written into.</summary>
internal static class PublicPage
{
    /// <summary>Which of the two languages this server writes the reader asked for.</summary>
    internal static bool WantsUkrainian(HttpRequest request)
        => request.Headers.AcceptLanguage.ToString()
            .Split(',')
            .Select(part => part.Split(';')[0].Trim())
            .Any(tag => tag.StartsWith("uk", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The look, in one place. The colours are the apps' own base palette
    /// (shared/tokens), copied here because a page this server writes loads
    /// no bundle; web/tests/tokens.spec.ts holds the two blocks below to that
    /// file, and the rules after them, and the roster's, name only these.
    /// </summary>
    private const string Style = """
          :root{--bg:#f4f2ed;--text:#1c1b18;--border:#e2ded4;--border-strong:#c9c4b6;--muted:#605d55;--faint:#6d695d;--accent:#4f46e5}
          @media (prefers-color-scheme:dark){
            :root{--bg:#17181c;--text:#eceef2;--border:#30333b;--border-strong:#454955;--muted:#9aa0ac;--faint:#888e99;--accent:#8b8ef7}
          }
          *{box-sizing:border-box}
          body{margin:0;background:var(--bg);color:var(--text);font:16px/1.55 system-ui,sans-serif;padding:2rem 1.25rem}
          main{max-width:34rem;margin:0 auto}
          main.wide{max-width:88rem}
          h1{font-size:1.6rem;margin:0 0 .25rem;letter-spacing:-.02em}
          .big{font-size:1.15rem;font-weight:700;margin:0 0 1.25rem}
          ul{list-style:none;padding:0;margin:0 0 1.25rem}
          li{padding:.5rem 0;border-bottom:1px solid var(--border)}
          .roles{color:var(--muted)}
          .lede{margin:0 0 1.25rem}
          footer{margin-top:2rem;color:var(--faint);font-size:.85rem}
          a{color:var(--accent)}
        """;

    /// <summary>The whole document around one page's own markup.</summary>
    /// <param name="uk">Ukrainian, as the reader asked.</param>
    /// <param name="title">The tab, and nothing else — cards add their own heading.</param>
    /// <param name="head">Whatever this page alone needs: og: tags, robots.</param>
    /// <param name="body">The inside of &lt;main&gt;, already escaped.</param>
    /// <param name="footer">The last line, which is not the same sentence on every page: a card's «посчитано по
    /// записанным сменам» says how its numbers were arrived at, and under a shared shift advert, where nothing was
    /// counted, it is not true. Null gives the neutral one.</param>
    /// <param name="wide">A wider column, for a page laid out as a table.</param>
    internal static string Render(bool uk, string title, string head, string body, string? footer = null, bool wide = false)
        => $"""
            <!doctype html>
            <html lang="{(uk ? "uk" : "ru")}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{title}</title>
            {head}
            <style>
            {Style}
            </style>
            </head>
            <body><main{(wide ? " class=\"wide\"" : "")}>
            {body}
            <footer>{footer ?? (uk ? "Оголошення з біржі" : "Объявление с биржи")} <a href="/">Shifter</a>.</footer>
            </main></body>
            </html>
            """;
}
