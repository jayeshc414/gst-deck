using System.Text.Json;
using System.Text.Json.Serialization;

namespace GstDeck.Data.Services;

/// <summary>A sample file that the demo offers in place of an upload. The path is below the demo folder.</summary>
public sealed record DemoFile(string Gstin, string Period, FileKind Kind, string Path) { [JsonIgnore] public string Name => System.IO.Path.GetFileName(Path); }

/// <summary>Something for a visitor to try, with the user name that fits it.</summary>
public sealed record DemoTry(string Title, string Say, string Button, string User, string Page);

/// <summary>
/// The online demo: made-up data that starts again at every start, and accounts that all visitors share.
/// In the office it is off and changes nothing.
/// </summary>
public sealed class Demo
{
    public static readonly Demo Off = new();
    private static readonly JsonSerializerOptions Plain = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Where the ready-made data is. Blank in the office.</summary>
    [JsonIgnore] public string Folder { get; private set; } = "";
    [JsonIgnore] public bool On => Folder.Length > 0;
    /// <summary>False while the owner has not set a good password. Nobody can sign in then.</summary>
    [JsonIgnore] public bool Ready { get; set; }
    /// <summary>The day on which the demo stands, because the made-up data belongs to it.</summary>
    public DateOnly Day { get; init; }
    public List<DemoFile> Files { get; init; } = [];
    public List<DemoTry> Try { get; init; } = [];

    [JsonIgnore] public string Database => Path.Combine(Folder, "gstdeck.db");
    [JsonIgnore] public string Stored => Path.Combine(Folder, "files");

    public static Demo Open(string folder)
    {
        var index = Path.Combine(folder, "demo.json");
        if (!File.Exists(index)) throw new InvalidOperationException($"The demo's data is not in {folder}. Make it with: dotnet run --project tools/GstDeck.Samples -- demo \"{folder}\"");
        var d = JsonSerializer.Deserialize<Demo>(File.ReadAllText(index), Plain)!; d.Folder = folder;
        return d;
    }
    public void Save(string folder) => File.WriteAllText(Path.Combine(folder, "demo.json"), JsonSerializer.Serialize(this, Plain));

    public IEnumerable<DemoFile> For(Workspace w, FileKind kind) => Files.Where(f => f.Gstin == w.Client.Gstin && f.Period == w.Period.Key && f.Kind == kind);

    /// <summary>Stops what one visitor could use to shut out or mislead the others.</summary>
    public void Refuse(string what) { if (On) throw new UserException($"The demo does not let anyone {what}, because all visitors share it."); }
}
