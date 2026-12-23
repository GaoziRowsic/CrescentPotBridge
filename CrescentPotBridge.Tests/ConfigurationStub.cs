// Only the persistence contract is needed to run migration tests outside Dalamud.
namespace Dalamud.Configuration;

public interface IPluginConfiguration
{
    int Version { get; set; }
}
