using SPTarkov.Server.Core.Models.Spt.Mod;

namespace Hideout.ServerMod;

public record ModMetadata : IModMetadata
{
    public const string VersionText = "0.1.0";

    public string ModGuid { get; init; } = "io.github.torim98.hideoutcontrol";
    public string Name { get; init; } = "Hideout Control";
    public string Author { get; init; } = "Torim98";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new(VersionText);
    public SemanticVersioning.Range SptVersion { get; init; } = new($"~{Hideout.Shared.SptSupport.Line}.0");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/Torim98/hideout-control";
    public string License { get; init; } = "MIT";
    public bool HasPrepatcher { get; init; } = false;
}
