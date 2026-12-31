using System.Net;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Servers.Http;

namespace Hideout.TestDevice;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "io.github.torim98.hideoutcontrol.testdevice";
    public string Name { get; init; } = "Hideout Control Test Device";
    public string Author { get; init; } = "Torim98";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("1.0.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
    public bool HasPrepatcher { get; init; } = false;
}

/// <summary>Wird vor allen anderen gefragt, setzt die Absenderadresse und lehnt dann ab.</summary>
[Injectable(TypePriority = -1000)]
public sealed class DeviceSwitch : IHttpListener
{
    public bool CanHandle(HttpContext context)
    {
        if (IPAddress.TryParse(context.Request.Headers["X-Test-Device"], out var address)) context.Connection.RemoteIpAddress = address;
        return false;
    }

    public Task HandleAsync(MongoId sessionId, HttpContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
