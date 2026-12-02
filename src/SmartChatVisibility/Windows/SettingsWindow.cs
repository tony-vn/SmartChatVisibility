using System;
using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SmartChatVisibility;

public sealed unsafe partial class Plugin
{
    // UI actions are queued for the existing game-thread update handler.
    private readonly ConcurrentQueue<string> settingsCommands = new();
    private bool settingsOpen;
    private int draftDelay;
    private int draftPadding;

    private void RegisterSettingsUi()
    {
        PluginInterface.UiBuilder.Draw += DrawSettingsUi;
        PluginInterface.UiBuilder.OpenConfigUi += OpenSettingsUi;
        PluginInterface.UiBuilder.OpenMainUi += OpenSettingsUi;
    }

    private void UnregisterSettingsUi()
    {
        PluginInterface.UiBuilder.Draw -= DrawSettingsUi;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenSettingsUi;
        PluginInterface.UiBuilder.OpenMainUi -= OpenSettingsUi;
        settingsOpen = false;
        while (settingsCommands.TryDequeue(out _)) { }
    }

    private void OpenSettingsUi()
    {
        if (!settingsOpen)
        {
            dependencyCheckDue = 0;
            draftDelay = Math.Clamp(config.HideDelayMs, 100, 10000);
            draftPadding = Math.Clamp(config.HoverPaddingPx, 0, 60);
        }
        settingsOpen = true;
    }

    private void QueueSettingsCommand(string command) => settingsCommands.Enqueue(command);

    private void DrainSettingsCommands()
    {
        while (settingsCommands.TryDequeue(out var command))
            OnCommand(CommandName, command);
    }

    private void DrawSettingsUi()
    {
        if (!settingsOpen) return;
        ImGui.SetNextWindowSize(new Vector2(470, 400), ImGuiCond.FirstUseEver);
        var draw = ImGui.Begin("Smart Chat Visibility ###SmartChatVisibilitySettings", ref settingsOpen);
        try
        {
            if (!draw) return;
            DrawDependencyStatus();
            ImGui.Separator();
            ImGui.TextUnformatted("Visibility settings");
            var enabled = config.Enabled;
            if (ImGui.Checkbox("Automatic hiding enabled", ref enabled))
                QueueSettingsCommand(enabled ? "on" : "off");
            var pinned = config.Pinned;
            if (ImGui.Checkbox("Pin chat open", ref pinned))
                QueueSettingsCommand(pinned ? "pin" : "unpin");
            ImGui.Separator();
            ImGui.TextUnformatted($"Current delay: {config.HideDelayMs} ms");
            ImGui.SliderInt("Hide delay (ms)", ref draftDelay, 100, 10000);
            ImGui.TextUnformatted($"Current hover padding: {config.HoverPaddingPx} px");
            ImGui.SliderInt("Hover padding (px)", ref draftPadding, 0, 60);
            if (ImGui.Button("Apply settings"))
            {
                if (draftDelay != config.HideDelayMs) QueueSettingsCommand($"delay {draftDelay}");
                if (draftPadding != config.HoverPaddingPx) QueueSettingsCommand($"padding {draftPadding}");
            }
            ImGui.SameLine();
            if (ImGui.Button("Reload saved values"))
            {
                draftDelay = Math.Clamp(config.HideDelayMs, 100, 10000);
                draftPadding = Math.Clamp(config.HoverPaddingPx, 0, 60);
            }
            ImGui.Separator();
            DrawRevealChannelSettings();
            ImGui.Separator();
            //if (ImGui.Button("Calibrate chat")) QueueSettingsCommand("calibrate");
            //ImGui.SameLine();
            //if (ImGui.Button("Test party reveal")) QueueSettingsCommand("testparty");
            //ImGui.SameLine();
            //if (ImGui.Button("Print status")) QueueSettingsCommand("status");
            //ImGui.Separator();
            //ImGui.TextUnformatted($"Enabled-channel messages detected: {enabledChannelMessagesSeen}");
            //ImGui.TextUnformatted($"Party messages detected: {partyMessagesSeen}");
            //ImGui.TextUnformatted($"Last enabled channel: {lastEnabledChannel}");
            //ImGui.TextUnformatted($"Last completed channel: {lastCompletedRevealChannel}");
            //ImGui.TextUnformatted($"Last completed hold: {lastCompletedPartySource}");
            //ImGui.TextUnformatted($"Measured visible: {lastCompletedPartyVisibleMs:0} ms / {lastCompletedPartyTargetMs:0} ms");
            //ImGui.TextUnformatted($"Early disappearances: {earlyPartyDisappearances}");
            //ImGui.TextUnformatted($"Hold interruptions: {partyHoldInterruptions}");
        }
        finally { ImGui.End(); }
    }
	
	private void DrawDependencyStatus()
    {
        RefreshDependencyStatus();
        ImGui.TextUnformatted("Dependencies");
        ImGui.TextColored(simpleTweaksColor, $"SimpleTweaks: {simpleTweaksStatus}");
        ImGui.TextColored(hideChatColor, $"Hide Chat: {hideChatStatus}");
        if (!string.IsNullOrEmpty(dependencyHint)) ImGui.TextWrapped(dependencyHint);
        ImGui.TextWrapped("Keep 'Hide Chat Automatically' disabled in SimpleTweaks.");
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
