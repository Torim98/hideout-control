using System.Text;
using Hideout.Shared;

namespace Hideout.Core;

public static class KeyList
{
    public static List<KeyLine> Read(SptInstall install)
    {
        var plugins = Path.Combine(install.Root, "BepInEx", "plugins");
        var files = Directory.Exists(plugins) ? Directory.GetFiles(plugins, "*.dll", SearchOption.AllDirectories).Select(File.ReadAllBytes).ToList() : [];
        // Die Kennung steht als Text in der DLL. Laden müsste man dafür das ganze Spiel
        return KeyOverview.Read(Path.Combine(install.Root, "BepInEx", "config"), Path.Combine(install.User, "sptSettings", "Control.ini"),
            guid => Encoding.UTF8.GetBytes(guid) is var wanted && files.Exists(file => file.AsSpan().IndexOf(wanted) >= 0));
    }
}
