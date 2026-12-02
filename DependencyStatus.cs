using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;

namespace SmartChatVisibility;

public sealed unsafe partial class Plugin
{
    // Read-only, UI-only dependency checks. No IPC, file edits, or command dispatch.
    private const string SimpleTweaksInternalName = "SimpleTweaksPlugin";
    private const string HideChatTypeName = "SimpleTweaksPlugin.Tweaks.Chat.HideChat";
    private const string RequiredChatCommand = "/chatvis";
    private static readonly Vector4 DependencyGood = new(0.35f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 DependencyWarning = new(1f, 0.78f, 0.30f, 1f);
    private static readonly Vector4 DependencyBad = new(1f, 0.40f, 0.40f, 1f);
    private long dependencyCheckDue;
    private string simpleTweaksStatus = "Checking...";
    private string hideChatStatus = "Checking...";
    private string dependencyHint = "";
    private Vector4 simpleTweaksColor = DependencyWarning;
    private Vector4 hideChatColor = DependencyWarning;

    // SimpleTweaks' CommandTweak registers a bound instance handler when enabled.
    // Inspect only the public command delegate's target type; never invoke it.
    // A changed implementation or wrapper may prevent identification; report
    // that as unverified instead of claiming the setting is disabled/enabled.
    private static bool IsHideChatHandler(IReadOnlyCommandInfo info) =>
        string.Equals(info.Handler.Target?.GetType().FullName, HideChatTypeName,
            StringComparison.Ordinal);

    private void RefreshDependencyStatus()
    {
        var now = Environment.TickCount64;
        if (now < dependencyCheckDue) return;
        dependencyCheckDue = now + 1000;
        simpleTweaksStatus = "Unknown";
        simpleTweaksColor = DependencyWarning;
        hideChatStatus = "Not verified";
        hideChatColor = DependencyWarning;
        dependencyHint = "";

        try
        {
            bool installed = false, loaded = false;
            foreach (var plugin in PluginInterface.InstalledPlugins)
            {
                if (!string.Equals(plugin.InternalName, SimpleTweaksInternalName,
                    StringComparison.OrdinalIgnoreCase)) continue;
                installed = true;
                loaded |= plugin.IsLoaded;
            }

            if (!installed)
            {
                simpleTweaksStatus = "Not installed (not listed)";
                simpleTweaksColor = DependencyBad;
                hideChatStatus = "Not checked";
                dependencyHint = "Install Simple Tweaks Plugin through Dalamud.";
                return;
            }
            if (!loaded)
            {
                simpleTweaksStatus = "Installed, not loaded";
                simpleTweaksColor = DependencyWarning;
                hideChatStatus = "Not checked";
                dependencyHint = "Enable Simple Tweaks Plugin in Dalamud.";
                return;
            }
            simpleTweaksStatus = "Installed and loaded";
            simpleTweaksColor = DependencyGood;

            var commands = Commands.Commands;
            if (commands.TryGetValue(RequiredChatCommand, out var command) && IsHideChatHandler(command))
            {
                hideChatStatus = "Enabled";
                hideChatColor = DependencyGood;
                return;
            }

            // Recent SimpleTweaks versions allow command customization. An
            // enabled tweak with a renamed command is not usable.
            foreach (var entry in commands)
            {
                if (!IsHideChatHandler(entry.Value)) continue;
                hideChatStatus = $"Enabled, command is {entry.Key}";
                hideChatColor = DependencyWarning;
                dependencyHint = "Restore Hide Chat's default /chatvis command in SimpleTweaks > Command Customization.";
                return;
            }

            if (commands.ContainsKey(RequiredChatCommand))
            {
                hideChatStatus = "/chatvis registered";
                hideChatColor = DependencyWarning;
            }
            else
            {
                hideChatStatus = "Unavailable (/chatvis missing)";
                hideChatColor = DependencyBad;
                dependencyHint = "Enable Hide Chat in SimpleTweaks and keep its default /chatvis command. If already enabled, check for a command conflict.";
            }
        }
        catch (Exception)
        {
            // A plugin may load/unload mid-check. Retry next second, with no
            // visibility effects and no recurring error messages in chat.
            hideChatStatus = "Not verified (retrying)";
            hideChatColor = DependencyWarning;
            dependencyHint = "Dependency check could not complete. It will retry automatically.";
        }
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
}
