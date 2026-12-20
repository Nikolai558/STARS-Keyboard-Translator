using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StarsKeyMapper;

/// <summary>Loads and saves the mapping as &lt;base&gt;.json (full detail) and &lt;base&gt;.csv (one summary row per key).</summary>
public sealed class MappingStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Write '&', '+', '<' etc. literally instead of & so device paths and "LCtrl+F2" stay readable.
        // (The relaxed encoder is only unsafe when JSON is embedded in HTML, which this file never is.)
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // Leave out fields that don't apply (e.g. vk on a button event).
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string JsonPath { get; }
    public string CsvPath { get; }
    public MappingFile Data { get; private set; } = new();

    /// <param name="basePath">Full path without extension.</param>
    public MappingStore(string basePath)
    {
        JsonPath = basePath + ".json";
        CsvPath = basePath + ".csv";
    }

    public bool Exists => File.Exists(JsonPath);

    public void Load()
    {
        Data = JsonSerializer.Deserialize<MappingFile>(File.ReadAllText(JsonPath), JsonOptions)
               ?? throw new InvalidDataException($"{JsonPath} is empty or not a mapping file.");
    }

    /// <summary>Discards loaded data and starts a fresh, empty mapping.</summary>
    public void Reset() => Data = new MappingFile();

    /// <summary>Renames existing output files to *.bak (replacing older backups) so a fresh start doesn't destroy them.</summary>
    public void BackUpExisting()
    {
        foreach (var path in new[] { JsonPath, CsvPath })
            if (File.Exists(path))
                File.Move(path, path + ".bak", overwrite: true);
    }

    /// <summary>Find (by name) or add a device record.</summary>
    public DeviceRecord GetDevice(string name)
    {
        var device = Data.Devices.Find(d => d.Name == name);
        if (device == null)
        {
            var (vid, pid, mi) = KeyAnalysis.ParseDeviceIds(name);
            device = new DeviceRecord { Name = name, VendorId = vid, ProductId = pid, InterfaceNumber = mi };
            Data.Devices.Add(device);
        }
        return device;
    }

    /// <summary>Adds or replaces (same label) a key, and records which devices it came from.</summary>
    public void PutKey(KeyRecord key)
    {
        // Replacing keeps the key's original position in the list.
        int index = Data.Keys.FindIndex(k => string.Equals(k.Label, key.Label, StringComparison.OrdinalIgnoreCase));
        RemoveKey(key.Label);
        Data.Keys.Insert(index >= 0 ? index : Data.Keys.Count, key);
        foreach (var ev in key.Events.Where(e => e.DeviceName != null))
        {
            var device = GetDevice(ev.DeviceName!);
            device.LastHandle = ev.DeviceHandle;
            if (!device.CapturedLabels.Contains(key.Label)) device.CapturedLabels.Add(key.Label);
        }
    }

    public void RemoveKey(string label)
    {
        Data.Keys.RemoveAll(k => string.Equals(k.Label, label, StringComparison.OrdinalIgnoreCase));
        foreach (var d in Data.Devices)
            d.CapturedLabels.RemoveAll(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase));
    }

    public KeyRecord? FindKey(string label) =>
        Data.Keys.Find(k => string.Equals(k.Label, label, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Writes JSON then CSV. Each file is written to a temp file and then moved over the real one, so a
    /// crash mid-write never leaves a half-written file. Returns a warning if the CSV couldn't be written
    /// (typically because it's open in Excel); the JSON is the source of truth and is always written first.
    /// </summary>
    public string? Save()
    {
        Data.UpdatedUtc = DateTime.UtcNow;
        WriteAtomically(JsonPath, JsonSerializer.Serialize(Data, JsonOptions));
        try
        {
            WriteAtomically(CsvPath, BuildCsv());
            return null;
        }
        catch (IOException ex)
        {
            return $"CSV not written ({ex.Message}). It will be retried on the next save.";
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, path, overwrite: true);
    }

    private string BuildCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Label,Sequence,Kind,Button,PrimaryVkHex,PrimaryVkDec,PrimaryKeyName,ScanCodeHex,Extended,Modifiers," +
                      "Injected,EventCount,Device,CollidesWithStandardKey,SameSequenceAs");
        foreach (var k in Data.Keys)
        {
            // Other STARS keys that send exactly the same thing can't be told apart by a translator.
            var same = Data.Keys.Where(o => o != k && o.Sequence.Length > 0 && o.Sequence == k.Sequence).Select(o => o.Label);
            string device = k.Devices.Count > 0 ? string.Join(" | ", k.Devices) : "unknown (all events swallowed)";

            sb.AppendLine(string.Join(",", new[]
            {
                k.Label, k.Sequence, k.PrimaryKind, k.PrimaryButton?.ToString() ?? "",
                k.PrimaryVkHex ?? "", k.PrimaryVk?.ToString() ?? "", k.PrimaryKeyName ?? "",
                k.PrimaryScanCodeHex ?? "", k.PrimaryExtended?.ToString() ?? "", k.Modifiers, k.AnyInjected.ToString(),
                k.Events.Count.ToString(), device, k.CollidesWithStandardKey.ToString(), string.Join(" | ", same),
            }.Select(Csv)));
        }
        return sb.ToString();
    }

    /// <summary>Quotes a CSV field if it contains a comma, quote or newline (RFC 4180).</summary>
    private static string Csv(string field) =>
        field.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
}
