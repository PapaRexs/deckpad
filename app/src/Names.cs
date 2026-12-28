namespace DeckPad;

/// <summary>
/// The words DeckPad uses for settings and messages: short standard names, or longer ones that explain more
/// ("Descriptive names" in the settings window). The gray hints are only shown with the descriptive ones. Both are written side by side where they are used: Names.Of("Step:", "Each click:").
/// </summary>
internal static class Names
{
    public static bool Descriptive;

    public static string Of(string standard, string descriptive) => Descriptive ? descriptive : standard;
}
