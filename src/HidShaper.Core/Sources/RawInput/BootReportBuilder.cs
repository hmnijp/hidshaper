namespace HidShaper.Core.Sources.RawInput;

/// <summary>Raw Input keyboard event fields (RAWKEYBOARD).</summary>
public readonly record struct RawKeyboardInput(ushort ScanCode, ushort Flags, ushort VKey);

/// <summary>Raw Input mouse event fields (RAWMOUSE).</summary>
public readonly record struct RawMouseInput(ushort Flags, ushort ButtonFlags, short ButtonData, int LastX, int LastY);

public static class RawInputFlags
{
    public const ushort KeyBreak = 0x0001;
    public const ushort KeyE0 = 0x0002;
    public const ushort KeyE1 = 0x0004;

    public const ushort MouseMoveAbsolute = 0x0001;

    public const ushort ButtonLeftDown = 0x0001;
    public const ushort ButtonLeftUp = 0x0002;
    public const ushort ButtonRightDown = 0x0004;
    public const ushort ButtonRightUp = 0x0008;
    public const ushort ButtonMiddleDown = 0x0010;
    public const ushort ButtonMiddleUp = 0x0020;
    public const ushort Button4Down = 0x0040;
    public const ushort Button4Up = 0x0080;
    public const ushort Button5Down = 0x0100;
    public const ushort Button5Up = 0x0200;
    public const ushort Wheel = 0x0400;
    public const ushort HorizontalWheel = 0x0800;
}

/// <summary>
/// Converts Raw Input keyboard events into standard 8-byte boot keyboard reports
/// (modifiers, reserved, 6 key usages). Shared by Raw Input and future Interception.
/// </summary>
public sealed class BootKeyboardReportBuilder
{
    private readonly SortedSet<byte> _pressed = [];
    private byte _modifiers;
    private byte[] _last = new byte[8];

    public byte[] CurrentReport() => Build();

    /// <summary>Applies one event; returns the new report or null when nothing changed.</summary>
    public byte[]? Process(RawKeyboardInput input)
    {
        if (input.VKey == 0xFF || input.ScanCode == 0xFF)
            return null;

        var keyUp = (input.Flags & RawInputFlags.KeyBreak) != 0;
        if (TryModifierBit(input, out var modifierBit))
        {
            var mask = (byte)(1 << modifierBit);
            if (keyUp)
                _modifiers &= (byte)~mask;
            else
                _modifiers |= mask;
        }
        else
        {
            if (!TryMapUsage(input, out var usage))
                return null;
            if (keyUp)
                _pressed.Remove(usage);
            else
                _pressed.Add(usage);
        }

        var report = Build();
        if (report.AsSpan().SequenceEqual(_last))
            return null;
        _last = report;
        return report;
    }

    private byte[] Build()
    {
        var report = new byte[8];
        report[0] = _modifiers;
        var slot = 2;
        foreach (var usage in _pressed)
        {
            if (slot >= report.Length)
                break;
            report[slot++] = usage;
        }

        return report;
    }

    private static bool TryModifierBit(RawKeyboardInput input, out int bit)
    {
        switch (input.VKey)
        {
            case 0xA2: // VK_LCONTROL
                bit = 0;
                return true;
            case 0xA0: // VK_LSHIFT
                bit = 1;
                return true;
            case 0xA4: // VK_LMENU
                bit = 2;
                return true;
            case 0x5B: // VK_LWIN
                bit = 3;
                return true;
            case 0xA3: // VK_RCONTROL
                bit = 4;
                return true;
            case 0xA1: // VK_RSHIFT
                bit = 5;
                return true;
            case 0xA5: // VK_RMENU
                bit = 6;
                return true;
            case 0x5C: // VK_RWIN
                bit = 7;
                return true;
        }

        if ((input.Flags & RawInputFlags.KeyE1) != 0)
        {
            bit = -1;
            return false;
        }

        var e0 = (input.Flags & RawInputFlags.KeyE0) != 0;
        switch (input.ScanCode)
        {
            case 0x1D:
                bit = e0 ? 4 : 0;
                return true;
            case 0x2A:
                bit = 1;
                return true;
            case 0x36:
                bit = 5;
                return true;
            case 0x38:
                bit = e0 ? 6 : 2;
                return true;
            default:
                bit = -1;
                return false;
        }
    }

    private static bool TryMapUsage(RawKeyboardInput input, out byte usage)
    {
        var e0 = (input.Flags & RawInputFlags.KeyE0) != 0;
        var e1 = (input.Flags & RawInputFlags.KeyE1) != 0;
        if (e1)
        {
            if (input.VKey == 0x13 || input.ScanCode is 0x1D or 0x45)
            {
                usage = 72; // Pause
                return true;
            }
        }

        if (e0)
        {
            switch (input.ScanCode)
            {
                case 0x1C: usage = 88; return true; // keypad enter
                case 0x35: usage = 84; return true; // keypad slash
                case 0x37: usage = 70; return true; // print screen
                case 0x46: usage = 72; return true; // pause / ctrl+break
                case 0x47: usage = 74; return true; // home
                case 0x48: usage = 82; return true; // up
                case 0x49: usage = 75; return true; // page up
                case 0x4B: usage = 80; return true; // left
                case 0x4D: usage = 79; return true; // right
                case 0x4F: usage = 77; return true; // end
                case 0x50: usage = 81; return true; // down
                case 0x51: usage = 78; return true; // page down
                case 0x52: usage = 73; return true; // insert
                case 0x53: usage = 76; return true; // delete
                case 0x5D: usage = 101; return true; // application
            }
        }
        else if (ScanCodeMap.TryGetValue(input.ScanCode, out usage))
        {
            return true;
        }

        return TryMapVKey(input.VKey, out usage);
    }

    private static bool TryMapVKey(ushort vkey, out byte usage)
    {
        if (vkey is >= 0x41 and <= 0x5A)
        {
            usage = (byte)(4 + (vkey - 0x41));
            return true;
        }

        if (vkey is >= 0x30 and <= 0x39)
        {
            usage = vkey == 0x30 ? (byte)39 : (byte)(29 + (vkey - 0x30));
            return true;
        }

        if (vkey is >= 0x70 and <= 0x7B)
        {
            usage = (byte)(58 + (vkey - 0x70));
            return true;
        }

        if (vkey is >= 0x60 and <= 0x69)
        {
            usage = vkey == 0x60 ? (byte)98 : (byte)(88 + (vkey - 0x60));
            return true;
        }

        switch (vkey)
        {
            case 0x08: usage = 42; return true;
            case 0x09: usage = 43; return true;
            case 0x0D: usage = 40; return true;
            case 0x13: usage = 72; return true;
            case 0x14: usage = 57; return true;
            case 0x1B: usage = 41; return true;
            case 0x20: usage = 44; return true;
            case 0x21: usage = 75; return true;
            case 0x22: usage = 78; return true;
            case 0x23: usage = 77; return true;
            case 0x24: usage = 74; return true;
            case 0x25: usage = 80; return true;
            case 0x26: usage = 82; return true;
            case 0x27: usage = 79; return true;
            case 0x28: usage = 81; return true;
            case 0x2C: usage = 70; return true;
            case 0x2D: usage = 73; return true;
            case 0x2E: usage = 76; return true;
            case 0x5D: usage = 101; return true;
            case 0x6A: usage = 85; return true;
            case 0x6B: usage = 87; return true;
            case 0x6D: usage = 86; return true;
            case 0x6E: usage = 99; return true;
            case 0x6F: usage = 84; return true;
            case 0x90: usage = 83; return true;
            case 0x91: usage = 71; return true;
            case 0xBA: usage = 51; return true;
            case 0xBB: usage = 46; return true;
            case 0xBC: usage = 54; return true;
            case 0xBD: usage = 45; return true;
            case 0xBE: usage = 55; return true;
            case 0xBF: usage = 56; return true;
            case 0xC0: usage = 53; return true;
            case 0xDB: usage = 47; return true;
            case 0xDC: usage = 49; return true;
            case 0xDD: usage = 48; return true;
            case 0xDE: usage = 52; return true;
            case 0xE2: usage = 100; return true;
            default:
                usage = 0;
                return false;
        }
    }

    private static readonly Dictionary<ushort, byte> ScanCodeMap = new()
    {
        [0x01] = 41, [0x02] = 30, [0x03] = 31, [0x04] = 32, [0x05] = 33, [0x06] = 34,
        [0x07] = 35, [0x08] = 36, [0x09] = 37, [0x0A] = 38, [0x0B] = 39,
        [0x0C] = 45, [0x0D] = 46, [0x0E] = 42, [0x0F] = 43,
        [0x10] = 20, [0x11] = 26, [0x12] = 8, [0x13] = 21, [0x14] = 23, [0x15] = 28,
        [0x16] = 24, [0x17] = 12, [0x18] = 18, [0x19] = 19, [0x1A] = 47, [0x1B] = 48,
        [0x1C] = 40, [0x1E] = 4, [0x1F] = 22, [0x20] = 7, [0x21] = 9, [0x22] = 10,
        [0x23] = 11, [0x24] = 13, [0x25] = 14, [0x26] = 15, [0x27] = 51, [0x28] = 52,
        [0x29] = 53, [0x2B] = 49, [0x2C] = 29, [0x2D] = 27, [0x2E] = 6, [0x2F] = 25,
        [0x30] = 5, [0x31] = 17, [0x32] = 16, [0x33] = 54, [0x34] = 55, [0x35] = 56,
        [0x37] = 85, [0x39] = 44, [0x3A] = 57,
        [0x3B] = 58, [0x3C] = 59, [0x3D] = 60, [0x3E] = 61, [0x3F] = 62, [0x40] = 63,
        [0x41] = 64, [0x42] = 65, [0x43] = 66, [0x44] = 67, [0x45] = 83, [0x46] = 71,
        [0x47] = 95, [0x48] = 96, [0x49] = 97, [0x4A] = 86, [0x4B] = 92, [0x4C] = 93,
        [0x4D] = 94, [0x4E] = 87, [0x4F] = 89, [0x50] = 90, [0x51] = 91, [0x52] = 98,
        [0x53] = 99, [0x56] = 100, [0x57] = 68, [0x58] = 69,
    };
}

/// <summary>
/// Converts Raw Input mouse events into 4-byte reports (buttons, X, Y, wheel).
/// Large movements are split into several reports so each delta fits int8.
/// </summary>
public sealed class BootMouseReportBuilder
{
    private byte _buttons;

    public byte[] CurrentReport() => [(byte)_buttons, 0, 0, 0];

    public IReadOnlyList<byte[]> Process(RawMouseInput input)
    {
        var buttonChanged = UpdateButtons(input.ButtonFlags);
        var absolute = (input.Flags & RawInputFlags.MouseMoveAbsolute) != 0;
        var dx = absolute ? 0 : input.LastX;
        var dy = absolute ? 0 : input.LastY;
        var wheel = (input.ButtonFlags & RawInputFlags.Wheel) != 0 ? input.ButtonData : 0;
        if (!buttonChanged && dx == 0 && dy == 0 && wheel == 0)
            return [];

        var reports = new List<byte[]>();
        var remainingWheel = Math.Clamp((int)wheel, -128, 127);
        var remainingX = dx;
        var remainingY = dy;
        var first = true;
        do
        {
            var stepX = Math.Clamp(remainingX, -127, 127);
            var stepY = Math.Clamp(remainingY, -127, 127);
            var stepWheel = first ? remainingWheel : 0;
            reports.Add([_buttons, unchecked((byte)(sbyte)stepX), unchecked((byte)(sbyte)stepY), unchecked((byte)(sbyte)stepWheel)]);
            remainingX -= stepX;
            remainingY -= stepY;
            remainingWheel = 0;
            first = false;
        }
        while (remainingX != 0 || remainingY != 0);

        return reports;
    }

    public byte Buttons => _buttons;

    private bool UpdateButtons(ushort flags)
    {
        var before = _buttons;
        if ((flags & RawInputFlags.ButtonLeftDown) != 0) _buttons |= 0x01;
        if ((flags & RawInputFlags.ButtonLeftUp) != 0) _buttons &= 0xFE;
        if ((flags & RawInputFlags.ButtonRightDown) != 0) _buttons |= 0x02;
        if ((flags & RawInputFlags.ButtonRightUp) != 0) _buttons &= 0xFD;
        if ((flags & RawInputFlags.ButtonMiddleDown) != 0) _buttons |= 0x04;
        if ((flags & RawInputFlags.ButtonMiddleUp) != 0) _buttons &= 0xFB;
        if ((flags & RawInputFlags.Button4Down) != 0) _buttons |= 0x08;
        if ((flags & RawInputFlags.Button4Up) != 0) _buttons &= 0xF7;
        if ((flags & RawInputFlags.Button5Down) != 0) _buttons |= 0x10;
        if ((flags & RawInputFlags.Button5Up) != 0) _buttons &= 0xEF;
        return before != _buttons;
    }
}
