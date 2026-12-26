namespace G7Pro;

// Persistence uses stable strings, never translated display names or enum ordinals.
// Accent identifies actions and the steering scale. Solid is for action
// surfaces; Ready provides a calm, high-contrast telemetry color.
internal sealed record PitPalette(string Id, string Name, bool Light, string Canvas, string Panel, string Recess,
    string Edge, string Ink, string Muted, string Accent, string Solid, string SelectedInk, string Inlay, string Ready)
{
    internal const string Red = "apex", Mono = "mono", Classic = "classic";
    internal static string Normalize(string id) => id is Mono or Classic ? id : Red;
    // Healthy telemetry is not a separate green theme. Red and monochrome
    // remain neutral, while the original fluorescent finish keeps its accent.
    // Warning/protection and fault colors stay distinct from healthy states.
    internal string Good => Id == Classic ? Accent : Ready;
    internal string Warm => Light ? "#775100" : "#F2D572";
    internal string Bad => Light ? "#9D104D" : "#FFA4B7";
    internal string Key => Id + (Light ? "-light" : "-dark");
    internal string Label => Name + (Light ? " · 浅色" : " · 深色");

    internal static readonly IReadOnlyList<PitPalette> Choices = Array.AsReadOnly<PitPalette>(
    [
        // Canonical website V8 palette, retained for the abstract HUD.
        new(Red, "竞速红", false, "#0D0F13", "#181B20", "#101318", "#41464F",
            "#F1F3F5", "#ADB3BE", "#FF6775", "#C92941", "#FFFFFF", "#FF6775", "#C7D1DE"),
        new(Mono, "黑白", false, "#080808", "#191919", "#101010", "#454545",
            "#FFFFFF", "#BCBCBC", "#F8F8F8", "#F8F8F8", "#101010", "#F6F6F6", "#E0E0E0"),
        new(Classic, "原版荧光", false, "#0C1117", "#19232D", "#111921", "#394B5B",
            "#E9EFF3", "#A8B3BF", "#D7F874", "#D7F874", "#101713", "#D7F874", "#83CCDA"),
        new(Red, "竞速红", true, "#E9EBEF", "#FFFFFF", "#F2F3F6", "#B7B9C2",
            "#191B21", "#545863", "#B80D29", "#BB122D", "#FFFFFF", "#FF6775", "#364150"),
        new(Mono, "黑白", true, "#EAEAEA", "#FFFFFF", "#F4F4F4", "#ADADAD",
            "#101010", "#494949", "#101010", "#101010", "#FFFFFF", "#F6F6F6", "#323232"),
        new(Classic, "原版荧光", true, "#E9EEF2", "#FFFFFF", "#E1E8EE", "#A9B8C5",
            "#141A21", "#455563", "#315C00", "#315C00", "#FFFFFF", "#D7F874", "#16616B")
    ]);

    internal static PitPalette Resolve(Preferences prefs) =>
        Choices.First(t => t.Light == prefs.Light && t.Id == Normalize(prefs.Livery));
}
