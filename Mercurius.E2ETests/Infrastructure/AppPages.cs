using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Mercurius.E2ETests.Infrastructure;

/// <summary>The addresses of every page in the web app, read from the built Mercurius.UI.dll (its @page lines).</summary>
public static class AppPages
{
    public static List<string> RouteTemplates(string mercuriusDllDirectory)
    {
        using var file = File.OpenRead(Path.Combine(mercuriusDllDirectory, "Mercurius.UI.dll"));
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        var routes = new List<string>();
        foreach (var handle in metadata.CustomAttributes)
        {
            var attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var constructor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference) continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)constructor.Parent);
            if (metadata.GetString(type.Name) != "RouteAttribute") continue;

            var value = metadata.GetBlobReader(attribute.Value);
            value.ReadUInt16(); // prolog
            routes.Add(value.ReadSerializedString()!);
        }
        return routes;
    }
}
