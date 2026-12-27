using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Hideout.Core;

/// <summary>
/// Findet die Weboberfläche einer Server-Mod, ohne die Mod zu laden. SPT nennt sie HomePage, manche Mods tragen dort nichts ein und
/// haben trotzdem eine Blazor-Seite.
/// </summary>
public static class ModPages
{
    private const string Field = "<HomePage>k__BackingField";

    public static string? Find(string folder)
    {
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.dll") : [])
            try
            {
                using var image = new PEReader(File.OpenRead(file));
                if (image.HasMetadata && Find(image, image.GetMetadataReader()) is { } page) return page;
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string? Find(PEReader image, MetadataReader reader)
    {
        string? route = null;
        foreach (var type in reader.TypeDefinitions.Select(reader.GetTypeDefinition))
        {
            foreach (var field in type.GetFields())
                if (reader.StringComparer.Equals(reader.GetFieldDefinition(field).Name, Field) && Assigned(image, reader, type, MetadataTokens(field)) is { } page) return page;
            foreach (var attribute in type.GetCustomAttributes().Select(reader.GetCustomAttribute))
                if (IsRoute(reader, attribute) && Text(reader, attribute) is { } found && found.StartsWith('/') && !found.Contains('{') && (route is null || found.Length < route.Length)) route = found;
        }
        return route;
    }

    private static int MetadataTokens(FieldDefinitionHandle field) => System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(field);

    /// <summary>Text, den der Konstruktor dem Feld gibt: ldstr, direkt gefolgt von stfld.</summary>
    private static string? Assigned(PEReader image, MetadataReader reader, TypeDefinition type, int field)
    {
        foreach (var method in type.GetMethods().Select(reader.GetMethodDefinition))
        {
            if (method.RelativeVirtualAddress == 0 || !reader.StringComparer.Equals(method.Name, ".ctor")) continue;
            var code = image.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
            for (var i = 0; i + 10 <= code.Length; i++)
                if (code[i] == 0x72 && code[i + 5] == 0x7D && BitConverter.ToInt32(code, i + 6) == field)
                {
                    var text = reader.GetUserString(System.Reflection.Metadata.Ecma335.MetadataTokens.UserStringHandle(BitConverter.ToInt32(code, i + 1) & 0xFFFFFF));
                    if (text.StartsWith('/')) return text;
                }
        }
        return null;
    }

    private static bool IsRoute(MetadataReader reader, CustomAttribute attribute)
    {
        if (attribute.Constructor.Kind != HandleKind.MemberReference || reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is not { Kind: HandleKind.TypeReference } parent) return false;
        var type = reader.GetTypeReference((TypeReferenceHandle)parent);
        return reader.StringComparer.Equals(type.Name, "RouteAttribute") && reader.StringComparer.Equals(type.Namespace, "Microsoft.AspNetCore.Components");
    }

    private static string? Text(MetadataReader reader, CustomAttribute attribute)
    {
        var blob = reader.GetBlobReader(attribute.Value);
        return blob.ReadUInt16() == 1 ? blob.ReadSerializedString() : null;
    }
}
