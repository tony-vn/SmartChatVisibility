using System;
using System.Collections.Generic;
using Dalamud.Game.Text;
using Dalamud.Bindings.ImGui;

namespace SmartChatVisibility;

public sealed unsafe partial class Plugin
{
    // Explicit allowlist: ordinary player channels only, never combat/system logs.
    private static readonly (XivChatType Kind, string Label)[] RevealChannelOptions =
    {
        (XivChatType.Party, "Party"),
        (XivChatType.CrossParty, "Cross-world Party"),
        (XivChatType.Alliance, "Alliance"),
        (XivChatType.Say, "Say"),
        (XivChatType.Yell, "Yell"),
        (XivChatType.Shout, "Shout"),
        (XivChatType.TellIncoming, "Tell (incoming)"),
        (XivChatType.TellOutgoing, "Tell (outgoing)"),
        (XivChatType.FreeCompany, "Free Company"),
        (XivChatType.NoviceNetwork, "Novice Network"),
        (XivChatType.PvPTeam, "PvP Team"),
        (XivChatType.Ls1, "Linkshell 1"),
        (XivChatType.Ls2, "Linkshell 2"),
        (XivChatType.Ls3, "Linkshell 3"),
        (XivChatType.Ls4, "Linkshell 4"),
        (XivChatType.Ls5, "Linkshell 5"),
        (XivChatType.Ls6, "Linkshell 6"),
        (XivChatType.Ls7, "Linkshell 7"),
        (XivChatType.Ls8, "Linkshell 8"),
        (XivChatType.CrossLinkShell1, "Cross-world Linkshell 1"),
        (XivChatType.CrossLinkShell2, "Cross-world Linkshell 2"),
        (XivChatType.CrossLinkShell3, "Cross-world Linkshell 3"),
        (XivChatType.CrossLinkShell4, "Cross-world Linkshell 4"),
        (XivChatType.CrossLinkShell5, "Cross-world Linkshell 5"),
        (XivChatType.CrossLinkShell6, "Cross-world Linkshell 6"),
        (XivChatType.CrossLinkShell7, "Cross-world Linkshell 7"),
        (XivChatType.CrossLinkShell8, "Cross-world Linkshell 8"),
    };

    private bool IsRevealChannelEnabled(XivChatType kind) =>
        config.RevealChannels?.Contains(kind) == true;

    private string EnabledChannelNames()
    {
        var names = new List<string>();
        foreach (var option in RevealChannelOptions)
            if (IsRevealChannelEnabled(option.Kind)) names.Add(option.Kind.ToString());
        return names.Count == 0 ? "none" : string.Join(", ", names);
    }

    private void ChangeRevealChannel(string[] parts)
    {
        if (parts.Length != 3 || !Enum.TryParse<XivChatType>(parts[1], true, out var kind) ||
            !Array.Exists(RevealChannelOptions, option => option.Kind == kind) ||
            (!parts[2].Equals("on", StringComparison.OrdinalIgnoreCase) &&
             !parts[2].Equals("off", StringComparison.OrdinalIgnoreCase)))
        {
            Error("Usage: /smartchat channel <channel enum name> on|off. Use /smartchat config or /smartchat channels.");
            return;
        }
        // Replace rather than mutate the set while the UI may be reading it.
        var next = new HashSet<XivChatType>(config.RevealChannels ?? Configuration.DefaultRevealChannels());
        if (parts[2].Equals("on", StringComparison.OrdinalIgnoreCase)) next.Add(kind);
        else next.Remove(kind);
        config.RevealChannels = next;
        Save();
        Log.Information("SmartChatVisibility: channel {Channel} reveal {State}.", kind, next.Contains(kind) ? "enabled" : "disabled");
    }

    private void DrawChannelCheckboxes(int start, int count)
    {
        for (var i = start; i < start + count; i++)
        {
            var option = RevealChannelOptions[i];
            var selected = IsRevealChannelEnabled(option.Kind);
            if (ImGui.Checkbox($"{option.Label}###RevealChannel{(ushort)option.Kind}", ref selected))
                QueueSettingsCommand($"channel {option.Kind} {(selected ? "on" : "off")}");
        }
    }

    private void DrawRevealChannelSettings()
    {
        ImGui.TextUnformatted("Reveal chat on messages from selected channels");
        ImGui.TextWrapped("Incoming and outgoing messages use the existing hide delay. Changes save immediately.");
        if (ImGui.CollapsingHeader("General chat channels")) DrawChannelCheckboxes(0, 11);
        if (ImGui.CollapsingHeader("Linkshells")) DrawChannelCheckboxes(11, 8);
        if (ImGui.CollapsingHeader("Cross-world Linkshells")) DrawChannelCheckboxes(19, 8);
        ImGui.TextWrapped($"Enabled: {EnabledChannelNames()}");
    }
}
