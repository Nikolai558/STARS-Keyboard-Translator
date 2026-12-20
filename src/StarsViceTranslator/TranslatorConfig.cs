using System.Text.Json;
using StarsKeyboard.Input;

namespace StarsViceTranslator;

/// <summary>Contents of vice-keymap.json.</summary>
public sealed class TranslatorConfig
{
    /// <summary>Process name of the app to translate for (without .exe). Keys are only sent while it's in front.</summary>
    public string TargetProcess { get; set; } = "vice";

    /// <summary>USB vendor/product id of the STARS keyboard. Buttons from other joysticks are ignored. Null = accept any.</summary>
    public string? VendorId { get; set; }
    public string? ProductId { get; set; }

    public List<ButtonMapping> Buttons { get; set; } = new();

    public static TranslatorConfig Load(string path) => Parse(File.ReadAllText(path), path);

    /// <summary>
    /// The key map compiled into the exe (vice-keymap.json as an embedded resource), so a single-file
    /// exe works with no other files. Used when no vice-keymap.json sits next to the exe.
    /// </summary>
    public static string BuiltInJson()
    {
        using var stream = typeof(TranslatorConfig).Assembly.GetManifestResourceStream("vice-keymap.json")
                           ?? throw new InvalidOperationException("Built-in key map resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static TranslatorConfig LoadBuiltIn() => Parse(BuiltInJson(), "built-in key map");

    private static TranslatorConfig Parse(string json, string source)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip, // allow // comments when hand-editing
            AllowTrailingCommas = true,
        };
        return JsonSerializer.Deserialize<TranslatorConfig>(json, options)
               ?? throw new InvalidDataException($"{source} is empty.");
    }

    /// <summary>Parses every mapping into button number -> chord. Throws one exception listing all bad entries.</summary>
    public Dictionary<int, (KeyChord Chord, string Label)> BuildMap()
    {
        var map = new Dictionary<int, (KeyChord, string)>();
        var errors = new List<string>();
        foreach (var b in Buttons)
        {
            if (string.IsNullOrWhiteSpace(b.Keys)) continue; // no vice equivalent
            try
            {
                if (!map.TryAdd(b.Button, (KeyChord.Parse(b.Keys), b.Label ?? $"Button {b.Button}")))
                    errors.Add($"button {b.Button} is listed twice");
            }
            catch (FormatException ex)
            {
                errors.Add($"button {b.Button}: {ex.Message}");
            }
        }
        if (errors.Count > 0) throw new InvalidDataException("Key map errors:\n" + string.Join("\n", errors));
        return map;
    }
}

public sealed class ButtonMapping
{
    public int Button { get; set; }
    public string? Label { get; set; }
    public string? Keys { get; set; }
    public string? Vice { get; set; } // description only
}
