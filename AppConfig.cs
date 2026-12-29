
namespace SansCloud.Media;

// Classi per la configurazione e lo stato, ora a livello di namespace
public class AppConfig
{
    public string DeviceName { get; set; } = string.Empty;
    public string BaseDestinationPath { get; set; } = string.Empty;
    public string DeviceRootPath { get; set; } = string.Empty;
    public string[] ImportantFolders { get; set; } = [];
    public bool EnableSmartRenaming { get; set; } = true;
}
