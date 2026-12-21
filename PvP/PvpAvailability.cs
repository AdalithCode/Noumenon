using Dalamud.Plugin;

namespace Noumenon.PvP;

internal static class PvpAvailability
{
    internal static bool IsEnabled(IDalamudPluginInterface pluginInterface) =>
        pluginInterface.InstalledPlugins.Any(plugin => plugin.IsLoaded &&
            string.Equals(plugin.InternalName, "PvpStats", StringComparison.OrdinalIgnoreCase));
}
