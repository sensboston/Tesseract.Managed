using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tesseract.Managed.Reader.Settings;

/// <summary>
/// Where the main window was when it was closed: the position of its corner in screen pixels, its size in device
/// independent units (the units of the window size) and whether it was maximized. Kept apart from <see cref="AppSettings"/>,
/// because those can be changed for one run from the command line and must not be saved then.
/// </summary>
public sealed class WindowPlacement
{
    public int X { get; set; }

    public int Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool Maximized { get; set; }

    /// <summary>The path of the file, next to the settings.</summary>
    public static string FilePath => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "window.json");

    /// <summary>Reads the placement; null if there is none yet or the file is damaged.</summary>
    public static WindowPlacement? Load(string? path = null)
    {
        try
        {
            string file = path ?? FilePath;
            if (!File.Exists(file))
            {
                return null;
            }
            WindowPlacement? placement = JsonSerializer.Deserialize(File.ReadAllText(file), PlacementJson.Default.WindowPlacement);
            return placement is { Width: > 0, Height: > 0 } ? placement : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes the placement; errors are ignored.</summary>
    public void Save(string? path = null)
    {
        try
        {
            string file = path ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this, PlacementJson.Default.WindowPlacement));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing to do: the next start just centers the window.
        }
    }
}

/// <summary>JSON for the placement, generated at build time so that the app can be trimmed.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(WindowPlacement))]
internal sealed partial class PlacementJson : JsonSerializerContext
{
}
