using System;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace SmartChatVisibility;

/// <summary>
/// Owns chat visibility but never simulates Enter or replaces native chat controls.
/// </summary>
public sealed unsafe partial class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly Configuration config;

    public Plugin()
    {
        config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.RevealChannels ??= Configuration.DefaultRevealChannels();
        // Only supported player channels may trigger reveals, even if a saved file was edited.
        config.RevealChannels.RemoveWhere(kind => !Array.Exists(RevealChannelOptions, option => option.Kind == kind));
        Commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Chat visibility: config, on, off, pin, unpin, toggle, delay <ms>, padding <px>, channels, channel <name> on|off."
        });
        RegisterSettingsUi();
        Framework.Update += OnUpdate;
        // Observe messages BEFORE plugins decide whether they are handled.
        // ChatMessageUnhandled does not run if a different plugin handles the message.
        Chat.ChatMessage += OnChatMessage;
        Log.Information("SmartChatVisibility loaded. Enable SimpleTweaks > Hide Chat; disable Hide Chat Automatically.");
    }

    private void Save() => PluginInterface.SavePluginConfig(config);

    public void Dispose()
    {
        UnregisterSettingsUi();
        Framework.Update -= OnUpdate;
        Chat.ChatMessage -= OnChatMessage;
        Commands.RemoveHandler(CommandName);
        // Never leave the user's chat hidden after disabling/unloading this plugin.
        SendVisibility(true);
    }
}
