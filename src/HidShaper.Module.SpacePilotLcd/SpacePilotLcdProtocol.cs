using HidShaper.Core.Profiles;

namespace HidShaper.Module.SpacePilotLcd;

/// <summary>SpacePilot-specific LCD protocol constants and display compatibility checks.</summary>
internal static class SpacePilotLcdProtocol
{
    public const int Width = 240;
    public const int Height = 64;
    public const int PageHeight = 8;
    public const int Pages = Height / PageHeight;

    public const int CursorReportId = 0x0C;
    public const int CursorReportLength = 4;
    public const int DataReportId = 0x0D;
    public const int DataColumns = 7;
    public const int RleReportId = 0x0E;
    public const int RlePairs = 3;
    public const int RlePairSize = 2;
    public const int SuppressReportId = 0x12;
    public static readonly byte[] SuppressPayload = [0x00, 0x00, 0x2F, 0x00, 0x00, 0x00];

    public const int DefaultKeepAlivePeriodMs = 5000;

    /// <summary>Returns null when the device display block is supported by this module.</summary>
    public static string? Validate(LcdBlock? lcd)
    {
        if (lcd is null)
            return "LCD is not available for the selected device";
        if (lcd.Kind != "bitmap")
            return $"SpacePilot LCD supports only bitmap displays (got '{lcd.Kind}')";
        if (lcd.Width != Width || lcd.Height != Height)
            return $"SpacePilot LCD requires {Width}x{Height} (got {lcd.Width}x{lcd.Height})";
        if (lcd.PixelFormat != "mono1")
            return $"SpacePilot LCD requires mono1 pixel format (got '{lcd.PixelFormat}')";
        if ((lcd.Layout?.PageHeight ?? PageHeight) != PageHeight)
            return $"SpacePilot LCD requires pageHeight {PageHeight} (got {lcd.Layout!.PageHeight})";
        if ((lcd.Layout?.BitOrder ?? "lsb-top") != "lsb-top")
            return $"SpacePilot LCD requires bitOrder lsb-top (got '{lcd.Layout!.BitOrder}')";
        return null;
    }
}
