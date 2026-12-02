using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Dalamud.Game.Text;

namespace SmartChatVisibility;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public int HideDelayMs { get; set; } = 900;
    public int HoverPaddingPx { get; set; } = 12;
    public bool Enabled { get; set; } = true;
    public bool Pinned { get; set; } = false;

    // An empty set means intentionally no channels.
    // Do not initialize the collection here: JSON deserialization must not merge in defaults.
    public HashSet<XivChatType>? RevealChannels { get; set; }

    internal static HashSet<XivChatType> DefaultRevealChannels() =>
        new() { XivChatType.Party, XivChatType.CrossParty };
}
