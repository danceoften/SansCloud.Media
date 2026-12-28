using System;
using System.Collections.Generic;

namespace SansCloud.Media;

public class SyncState
{
    public Dictionary<string, DateTime> LastSyncByFolder { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
