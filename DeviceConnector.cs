using System;
using System.Collections.Generic;
using System.Linq;
using MediaDevices;

namespace SansCloud.Media;

public static class DeviceConnector
{
    public static MediaDevice? FindDevice(string deviceName)
    {
        List<MediaDevice> devices = [];
        MediaDevice? selected = null;
        try
        {
            devices = [.. MediaDevice.GetDevices()];
            selected = devices.FirstOrDefault(d =>
                string.Equals(d.FriendlyName, deviceName, StringComparison.OrdinalIgnoreCase));

            if (selected == null)
            {
                Console.WriteLine($"[FATAL] Dispositivo non trovato: '{deviceName}'. Assicurarsi che sia connesso e visibile.");
                return null;
            }

            Console.WriteLine($"[INFO] Dispositivo trovato: {selected.FriendlyName}");
            return selected;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FATAL] Errore durante la ricerca dei dispositivi. Errore: {ex.Message}");
            return null;
        }
        finally
        {
            foreach (var device in devices)
            {
                if (!ReferenceEquals(device, selected))
                    device.Dispose();
            }
        }
    }
}
