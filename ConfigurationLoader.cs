using System.Text.Json;

namespace SansCloud.Media;

public sealed record class ConfigError(string Message);

public union ConfigLoadResult(AppConfig, ConfigError);

// Classe dedicata al caricamento e alla validazione della configurazione
public static class ConfigurationLoader
{
    public static ConfigLoadResult Load(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
                return new ConfigError($"File di configurazione '{filePath}' non trovato.");

            string jsonConfigString = File.ReadAllText(filePath);
            var config = JsonSerializer.Deserialize<AppConfig>(jsonConfigString);
            if (config == null)
                return new ConfigError("La configurazione non è stata caricata correttamente (il file JSON potrebbe essere vuoto o malformato).");

            return Validate(config);
        }
        catch (Exception ex)
        {
            return new ConfigError($"Errore critico durante la lettura della configurazione: {ex.Message}");
        }
    }

    public static ConfigLoadResult Validate(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.DeviceName))
            return new ConfigError("Configurazione non valida: 'DeviceName' mancante o vuoto.");

        if (string.IsNullOrWhiteSpace(config.BaseDestinationPath))
            return new ConfigError("Configurazione non valida: 'BaseDestinationPath' mancante o vuoto.");

        if (string.IsNullOrWhiteSpace(config.DeviceRootPath))
            return new ConfigError("Configurazione non valida: 'DeviceRootPath' mancante o vuoto.");

        if (config.ImportantFolders == null || config.ImportantFolders.Length == 0)
            return new ConfigError("Configurazione non valida: 'ImportantFolders' deve contenere almeno una cartella.");

        if (config.ImportantFolders.Any(string.IsNullOrWhiteSpace))
            return new ConfigError("Configurazione non valida: 'ImportantFolders' contiene una voce vuota.");

        return config;
    }
}
