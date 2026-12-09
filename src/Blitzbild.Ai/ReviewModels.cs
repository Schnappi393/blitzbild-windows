namespace Blitzbild.Ai;

public sealed record PhotoVerdict(
    int Composition,
    int Light,
    int Moment,
    int Craft,
    string Reason)
{
    public int Score =>
        (int)Math.Round((Composition * 30 + Light * 20 + Moment * 35 + Craft * 15) / 100.0, MidpointRounding.AwayFromZero);

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Reason) &&
        InRange(Composition) &&
        InRange(Light) &&
        InRange(Moment) &&
        InRange(Craft);

    private static bool InRange(int value) => value is >= 0 and <= 100;
}

public sealed record BookVerdict(
    IReadOnlyList<int> Ranking,
    string Reason);
