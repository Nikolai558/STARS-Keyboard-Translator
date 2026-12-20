namespace StarsKeyboard.Input;

/// <summary>What changed between two HID reports from one device.</summary>
/// <param name="Pressed">Buttons that went down.</param>
/// <param name="Released">Buttons that went up.</param>
/// <param name="ReportChanged">True if the report bytes differ from the previous report at all
/// (also true when only non-button data such as an axis changed).</param>
public sealed record HidButtonChange(ushort[] Pressed, ushort[] Released, bool ReportChanged);

/// <summary>
/// Turns a stream of HID reports into button press/release events by remembering the previous
/// report and button set per device. Devices send a report whenever anything changes, and each
/// report lists every button that is currently down, so diffing consecutive reports gives the edges.
/// Not thread-safe; call from one thread (the input thread) or lock around it.
/// </summary>
public sealed class HidButtonTracker
{
    private readonly Dictionary<IntPtr, (byte[] Report, ushort[] Buttons)> _last = new();

    /// <summary>Returns the change caused by this report. The first report from a device counts as a change from "nothing pressed".</summary>
    public HidButtonChange Update(RawHidEvent e)
    {
        bool known = _last.TryGetValue(e.DeviceHandle, out var last);
        if (known && last.Report.AsSpan().SequenceEqual(e.Report))
            return new HidButtonChange(Array.Empty<ushort>(), Array.Empty<ushort>(), false);

        ushort[] previous = known ? last.Buttons : Array.Empty<ushort>();
        // A report without button data (a different report ID) leaves the button state as it was.
        ushort[] current = e.PressedButtons ?? previous;
        _last[e.DeviceHandle] = (e.Report, current);

        return new HidButtonChange(current.Except(previous).ToArray(), previous.Except(current).ToArray(), known);
    }
}
