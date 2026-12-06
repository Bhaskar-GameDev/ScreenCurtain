namespace ScreenCurtain.Models;

/// <summary>One connected monitor. All numbers are real (physical) pixels.</summary>
public sealed record MonitorInfo(
    string DeviceName,
    int Number,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsPrimary)
{
    public string DisplayName =>
        $"Monitor {Number} ({Width} x {Height}{(IsPrimary ? ", main" : "")})";
}
