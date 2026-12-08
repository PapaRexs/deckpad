using System.Linq;

namespace DeckPad;

/// <summary>Symbols from the "Segoe MDL2 Assets" font that ships with Windows 10 and 11.</summary>
internal static class Symbols
{
    public const string FontName = "Segoe MDL2 Assets";

    public static readonly (string Name, char Glyph)[] All =
    {
        ("Play", ''), ("Pause", ''), ("Previous", ''), ("Next", ''), ("Stop", ''),
        ("Volume", ''), ("Volume up", ''), ("Volume down", ''), ("Mute", ''), ("Microphone", ''),
        ("Headphones", ''), ("Music", ''), ("Video", ''), ("Camera", ''), ("Picture", ''),
        ("Globe", ''), ("Mail", ''), ("Chat", ''), ("Phone", ''), ("People", ''),
        ("Folder", ''), ("File Explorer", ''), ("Document", ''), ("Download", ''), ("Save", ''),
        ("Print", ''), ("Copy", ''), ("Paste", ''), ("Cut", ''), ("Clipboard", ''),
        ("Undo", ''), ("Redo", ''), ("Edit", ''), ("Delete", ''), ("Calculator", ''),
        ("Calendar", ''), ("Clock", ''), ("Search", ''), ("Settings", ''), ("Home", ''),
        ("Monitor", ''), ("Game", ''), ("Keyboard", ''), ("Mouse", ''), ("Text", ''),
        ("Command", ''), ("Activity", ''), ("Apps", ''), ("Lock", ''), ("Power", ''),
        ("Brightness", ''), ("Wi-Fi", ''), ("Bluetooth", ''), ("Refresh", ''), ("Add", ''),
        ("Back", ''), ("Forward", ''), ("Up", ''), ("Down", ''), ("Share", ''),
        ("Star", ''), ("Heart", ''), ("Emoji", ''), ("Cloud", ''), ("Shop", ''),
        ("Flag", ''), ("Light bulb", ''), ("Map", ''), ("Bell", ''), ("Car", ''),
        ("Airplane", ''), ("Pin", ''), ("Robot", ''), ("Book", ''), ("School", ''),
        ("Puzzle", ''), ("Bug", ''), ("News", ''), ("Tag", ''),
    };

    public static char Get(string name)
    {
        if (string.IsNullOrEmpty(name)) return '\0';
        var hit = All.FirstOrDefault(s => string.Equals(s.Name, name, System.StringComparison.OrdinalIgnoreCase));
        return hit.Name == null ? '\0' : hit.Glyph;
    }
}
