using System.Globalization;

namespace DocLensMcp.Ingestion;

/// <summary>
/// How pieces are sized: in the tokens <paramref name="Counter"/> counts, each at most <paramref name="MaxTokens"/>, and,
/// when a model reads them in a window of <paramref name="Window"/> tokens, each small enough that the model's document
/// prompt (<paramref name="Prompt"/>), the piece's title, heading path and table header (<see cref="EmbeddedText"/>) and its
/// text fit in the window together. <paramref name="Name"/> says whose tokens these are; an index whose pieces were cut another way
/// is cut again (<see cref="Cut"/>).
/// </summary>
internal sealed record PieceSizing(ITokenCounter Counter, int MaxTokens, int? Window, string Prompt, string Name)
{
    /// <summary>
    /// What the window is divided by for the most room the prompt and what a piece is embedded under, its title, heading
    /// path and table header, are given: half the window, so every piece has the other half however long those are. When
    /// they are longer than their room they are charged their room and no more, so no title, heading path or table header,
    /// from any format, cuts a document into slivers; the model then reads them with as much of the piece as its window
    /// still holds.
    /// </summary>
    public const int HeaderShare = 2;

    /// <summary>Pieces sized with no model: approximate tokens, at most the default size each.</summary>
    public static PieceSizing Approximate { get; } =
        new(new ApproximateTokenCounter(), PieceCutter.DefaultMaxTokens, null, "", "approximate tokens of four characters");

    /// <summary>What an index records about how its pieces were cut, so a load that cuts them otherwise rebuilds it.</summary>
    public string Cut => Window is { } window
        ? string.Create(CultureInfo.InvariantCulture, $"{Name}, at most {MaxTokens} a piece within a window of {window}")
        : string.Create(CultureInfo.InvariantCulture, $"{Name}, at most {MaxTokens} a piece");

    /// <summary>
    /// The most tokens a piece under <paramref name="title"/>, <paramref name="headingPath"/> and
    /// <paramref name="tableHeader"/> may hold: the size limit, or less when the window leaves less room beside the prompt
    /// and those, which are given at most the window over <see cref="HeaderShare"/>.
    /// </summary>
    public int LimitFor(string title, string headingPath, string? tableHeader)
    {
        if (Window is not { } window)
            return MaxTokens;
        var header = Math.Min(Counter.Count(Prompt + EmbeddedText.Header(title, headingPath, tableHeader)), window / HeaderShare);
        return Math.Clamp(window - header, 1, MaxTokens);
    }
}
