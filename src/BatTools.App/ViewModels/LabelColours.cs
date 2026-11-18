namespace BatTools.App.ViewModels;

/// <summary>Colours that only tell values apart (not game colours): hues spread by the golden angle, value 0 is dimmer.</summary>
public static class LabelColours
{
    public static uint Colour(int value)
    {
        var hue = value * 137.508 % 360.0;
        var (r, g, b) = HsvToRgb(hue, 0.65, value == 0 ? 0.55 : 0.95);
        return 0xFF000000u | (uint)r << 16 | (uint)g << 8 | (uint)b;
    }

    /// <summary>A grey for a byte value, 0 black to 255 white.</summary>
    public static uint Grey(int value)
    {
        var v = (uint)Math.Clamp(value, 0, 255);
        return 0xFF000000u | v << 16 | v << 8 | v;
    }

    private static (int R, int G, int B) HsvToRgb(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }
}
