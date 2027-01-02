namespace WuberHelper;

/// <summary>
/// Wuber saves each character under its lower-case name. The windows show it with capitals; what is saved and sent
/// is the saved name, untouched.
/// </summary>
internal static class CharacterName
{
    /// <summary>The first letter of each part (first name, surname) upper-case, the rest as saved.</summary>
    internal static string Display(string name) =>
        string.Join(' ', name.Split(' ').Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
}
