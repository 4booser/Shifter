namespace Shifter.Application.Common.Look;

/// <summary>
/// The colours of what the server draws on paper: the month's letter and the
/// income statement. They are the light half of the apps' base palette
/// (shared/tokens), copied because C# cannot import it; web/tests/tokens.spec.ts
/// holds every value here to that file, and holds the letter and the PDF to
/// naming no colour of their own.
/// </summary>
/// <remarks>
/// Light only. A letter is opened in a mail client that paints its own ground
/// and has no say over the reader's dark mode, and a PDF is a page.
/// </remarks>
public static class Paper
{
    /// <summary>A well inside a card, the one tinted ground the letter has.</summary>
    public const string Surface2 = "#f1efe9";

    public const string Border = "#e2ded4";

    public const string BorderStrong = "#c9c4b6";

    public const string Text = "#1c1b18";

    /// <summary>Secondary text: a caption, a row's label.</summary>
    public const string Muted = "#605d55";

    /// <summary>The quietest text: a footnote, the way out of the letter.</summary>
    public const string Faint = "#6d695d";
}
