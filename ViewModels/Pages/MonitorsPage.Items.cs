namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// One monitor as drawn in the diagram on the Monitors page.
/// Position and size are real pixels, exactly as Windows arranges the monitors.
/// </summary>
public sealed record MonitorDiagramItem(
    string DeviceName,
    int Number,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsPrimary,
    bool IsCovered,
    bool IsMirror);

/// <summary>One entry of the "which monitor does Mode 2 mirror" list. DeviceName "" = the main monitor.</summary>
public sealed record MirrorChoice(string DeviceName, string Name);

/// <summary>One entry of the Share Window picture size list.</summary>
public sealed record PictureSizeChoice(string Key, string Name);

/// <summary>One entry of the frames-per-second list.</summary>
public sealed record FrameRateChoice(int Value, string Name);
