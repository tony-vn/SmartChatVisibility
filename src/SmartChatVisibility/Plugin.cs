using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Dalamud.Game.Command;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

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

    private const string CommandName = "/smartchat";
    private static readonly string[] AddonNames =
    {
        "ChatLog", "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3"
    };

    private readonly Configuration config;
    private readonly Dictionary<string, Area> lastAreas = new();
    private DateTime lastActivityUtc = DateTime.UtcNow;
    private bool initialized;
    private bool requestedVisible = true;
    private bool contextMenuAttached;
    private bool draggingFromChat;
    private bool lastFocused;
    private bool lastHovered;
    private int lastMouseX;
    private int lastMouseY;
    private bool mouseValid;
    private bool missingChatvisReported;
    private int externalRevealCount;
    private int externalHideCount;
    private DateTime lastPartyMessageUtc = DateTime.MinValue;
    private DateTime lastAnyChatMessageUtc = DateTime.MinValue;
    // A party hold starts on the first FRAME where the chat root is confirmed
    // visible. Starting it on the message event can consume the timer while
    // the UI is still hidden or while another tweak is restoring the window.
    private bool partyHoldAwaitingVisibleFrame;
    private DateTime lastPartyHoldStartUtc = DateTime.MinValue;
    // Stopwatch is monotonic: party timing is unaffected by Windows clock adjustments.
    private long partyHoldEndTick;
    private long partyHoldStartTick;
    private int partyHoldTargetMs;
    private long lastHideCommandTick;
    private bool hasObservedDisplayedState;
    private bool wasActuallyDisplayed;
    private double lastCompletedPartyVisibleMs = -1;
    private double lastCompletedPartyTargetMs = -1;
    private string lastPartyHideCause = "none";
    private string lastCompletedPartySource = "none";
    private DateTime lastPartyDisappearanceUtc = DateTime.MinValue;
    private int earlyPartyDisappearances;
    private int observedPartyDisappearances;
    private int pluginPartyHides;
    private int outsidePartyHides;
    private int lastSeenVisiblePanels;
    private DateTime lastShowAttemptUtc = DateTime.MinValue;
    private DateTime lastAutomaticHideUtc = DateTime.MinValue;
    private DateTime lastExternalHideUtc = DateTime.MinValue;
    private int partyHoldStarts;
    private int partyHoldInterruptions;
    private int automaticHides;
    private XivChatType lastChatKind = XivChatType.None;
    private int partyMessagesSeen;
    private int chatMessagesSeen;
    private int testPartyRequests;
    private int pendingPartyReveals;
    // The real IChatGui.ChatMessage callback can precede the game's final
    // chat-window update; a macro test also used to emit a synthetic Chat.Print.
    // Delay the reveal by two framework updates and require two consecutive
    // displayed frames before starting the full visibility interval.
    private long updateFrame;
    private long partyRevealReadyFrame;
    private int consecutivePartyVisibleFrames;
    private string queuedPartySource = "none";
    private string lastPartySource = "none";
    private int partyShowRetries;
    private int realPartyReveals;
    private int simulatedPartyReveals;
    private bool? lastShowCommandSucceeded;
    private int enabledChannelMessagesSeen;
    private XivChatType lastEnabledChannel = XivChatType.None;
    private XivChatType queuedRevealChannel = XivChatType.None;
    private XivChatType activeRevealChannel = XivChatType.None;
    private XivChatType lastCompletedRevealChannel = XivChatType.None;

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

    private void Message(string value) => Chat.Print(value, "SmartChat");
    private void Error(string value) => Chat.PrintError(value, "SmartChat");

    private static long ClockNow() => Stopwatch.GetTimestamp();

    private static long DurationTicks(int milliseconds) =>
        (long)Math.Ceiling(milliseconds * (double)Stopwatch.Frequency / 1000.0);

    private static double ElapsedMilliseconds(long startTick, long endTick) =>
        startTick == 0 ? 0 : (endTick - startTick) * 1000.0 / Stopwatch.Frequency;

    private bool HoldRunning(long tick) => partyHoldEndTick != 0 && tick < partyHoldEndTick;

    // Record the time that the game's chat root AND addon were actually observed
    // on screen, instead of reporting only the age of the last notification.
    private void RecordPartyDisappearance(long tick)
    {
        if (partyHoldStartTick == 0) return;
        lastCompletedPartyVisibleMs = ElapsedMilliseconds(partyHoldStartTick, tick);
        lastCompletedPartyTargetMs = partyHoldTargetMs;
        lastCompletedPartySource = lastPartySource;
        lastCompletedRevealChannel = activeRevealChannel;
        lastPartyDisappearanceUtc = DateTime.UtcNow;
        observedPartyDisappearances++;
        // Our hide command should have happened within the previous half-second.
        var ours = lastHideCommandTick != 0 &&
            ElapsedMilliseconds(lastHideCommandTick, tick) >= 0 &&
            ElapsedMilliseconds(lastHideCommandTick, tick) <= 500;
        lastPartyHideCause = ours ? "SmartChatVisibility /chatvis hide" : "outside/unknown";
        if (ours) pluginPartyHides++; else outsidePartyHides++;
        if (lastCompletedPartyVisibleMs + 50 < lastCompletedPartyTargetMs)
            earlyPartyDisappearances++;
        partyHoldStartTick = 0;
    }

    private int CountVisibleChatPanels()
    {
        var visible = 0;
        for (var i = 0; i < 4; i++)
        {
            var panel = GameGui.GetAddonByName<AtkUnitBase>($"ChatLogPanel_{i}");
            if (panel != null && panel->IsReady && panel->IsVisible &&
                panel->RootNode != null && panel->RootNode->IsVisible())
                visible++;
        }
        return visible;
    }

    private bool SendVisibility(bool show)
    {
        var command = show ? "/chatvis show" : "/chatvis hide";
        var success = Commands.ProcessCommand(command);
        if (show)
        {
            lastShowAttemptUtc = DateTime.UtcNow;
            lastShowCommandSucceeded = success;
        }
        if (!success)
        {
            if (!missingChatvisReported)
            {
                missingChatvisReported = true;
                Log.Error("Could not dispatch {Command}. Enable the Hide Chat tweak in SimpleTweaks.", command);
                Error("/chatvis is unavailable. Enable SimpleTweaks > Hide Chat (command tweak); disable Hide Chat Automatically.");
            }
            return false;
        }

        missingChatvisReported = false;
        if (!show) lastHideCommandTick = ClockNow();
        requestedVisible = show;
        return true;
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var verb = parts.Length == 0 ? "status" : parts[0].ToLowerInvariant();
        switch (verb)
        {
            case "config":
            case "ui":
                OpenSettingsUi();
                return;
            case "on":
            case "resume":
                config.Enabled = true;
                initialized = false;
                lastActivityUtc = DateTime.UtcNow;
                Save();
                Message("Automatic visibility enabled.");
                return;
            case "off":
            case "pause":
                config.Enabled = false;
                config.Pinned = false;
                Save();
                SendVisibility(true);
                Message("Automatic visibility disabled; chat requested visible.");
                return;
            case "pin":
                config.Pinned = true;
                config.Enabled = true;
                lastActivityUtc = DateTime.UtcNow;
                Save();
                SendVisibility(true);
                Message("Chat pinned open. /smartchat unpin to return to automatic hiding.");
                return;
            case "unpin":
                config.Pinned = false;
                lastActivityUtc = DateTime.UtcNow;
                Save();
                Message("Chat unpinned.");
                return;
            case "toggle":
                config.Pinned = !config.Pinned;
                if (config.Pinned)
                {
                    config.Enabled = true;
                    lastActivityUtc = DateTime.UtcNow;
                    SendVisibility(true);
                }
                else
                {
                    lastActivityUtc = DateTime.UtcNow;
                }
                Save();
                Message(config.Pinned ? "Chat pinned open." : "Chat unpinned.");
                return;
            case "calibrate":
                SendVisibility(true);
                initialized = true;
                lastActivityUtc = DateTime.UtcNow;
                CaptureAreas();
                Message($"Requested chat visible and captured {lastAreas.Count} chat region(s). Move the mouse over chat, then /smartchat status.");
                return;
            case "delay":
                if (parts.Length > 1 && int.TryParse(parts[1], out var delay) && delay >= 100 && delay <= 10000)
                {
                    config.HideDelayMs = delay;
                    Save();
                    Message($"Hide delay set to {delay} ms.");
                }
                else Error("Usage: /smartchat delay 100..10000 (milliseconds)");
                return;
            case "padding":
                if (parts.Length > 1 && int.TryParse(parts[1], out var padding) && padding >= 0 && padding <= 60)
                {
                    config.HoverPaddingPx = padding;
                    Save();
                    Message($"Hover padding set to {padding} px.");
                }
                else Error("Usage: /smartchat padding 0..60 (pixels)");
                return;
            case "channels":
                Message($"Enabled reveal channels: {EnabledChannelNames()}");
                return;
            case "channel":
                ChangeRevealChannel(parts);
                return;
            case "testparty":
                if (!config.Enabled)
                {
                    Error("Automatic visibility is disabled. Run /smartchat on first.");
                    return;
                }
                // Exercise precisely the same reveal path as a real party event,
                // without sending a chat message or changing partyMessagesSeen.
                pendingPartyReveals++;
                queuedPartySource = "simulated";
                queuedRevealChannel = XivChatType.Party;
                testPartyRequests++;
                // Do NOT call Chat.Print here: unlike a real party message it
                // injects another log event and can make this test misleading.
                Log.Information("SmartChatVisibility: simulated party reveal queued; check /smartchat status after the hold.");
                return;
            case "status":
            {
                var addon = GameGui.GetAddonByName<AddonChatLog>("ChatLog");
                // SimpleTweaks /chatvis toggles the root node, not AtkUnitBase.IsVisible.
                var addonVisible = addon != null && addon->IsVisible;
                var rootVisible = addon != null && addon->RootNode != null && addon->RootNode->IsVisible();
                var focused = IsChatInputFocused(addon, out var componentActive, out var nodeMatches, out var gameTextInputActive);
                var now = DateTime.UtcNow;
                var partyAgeMs = lastPartyMessageUtc == DateTime.MinValue ? "none" : $"{(now - lastPartyMessageUtc).TotalMilliseconds:0}";
                var chatAgeMs = lastAnyChatMessageUtc == DateTime.MinValue ? "none" : $"{(now - lastAnyChatMessageUtc).TotalMilliseconds:0}";
                var tick = ClockNow();
                var framesUntilReveal = Math.Max(0L, partyRevealReadyFrame - updateFrame);
                var holdLeftMs = partyHoldAwaitingVisibleFrame
                    ? 0 : partyHoldEndTick == 0 ? 0 : Math.Max(0, ElapsedMilliseconds(tick, partyHoldEndTick));
                var activeHoldMs = !HoldRunning(tick) || partyHoldStartTick == 0
                    ? 0 : ElapsedMilliseconds(partyHoldStartTick, tick);
                var lastDisappearanceAgeMs = lastPartyDisappearanceUtc == DateTime.MinValue
                    ? "none" : $"{(now - lastPartyDisappearanceUtc).TotalMilliseconds:0}";
                var ownHideAgeMs = lastAutomaticHideUtc == DateTime.MinValue ? "none" : $"{(now - lastAutomaticHideUtc).TotalMilliseconds:0}";
                var externalHideAgeMs = lastExternalHideUtc == DateTime.MinValue ? "none" : $"{(now - lastExternalHideUtc).TotalMilliseconds:0}";
                var visibleSinceMs = lastPartyHoldStartUtc == DateTime.MinValue ? "none" : $"{(now - lastPartyHoldStartUtc).TotalMilliseconds:0}";
                Message($"enabled={config.Enabled}, pinned={config.Pinned}, requestedVisible={requestedVisible}, actualRootVisible={rootVisible}, addonVisible={addonVisible}, inputFocused={focused}, componentActive={componentActive}, focusedNodeMatches={nodeMatches}, gameTextInputActive={gameTextInputActive}, lastFocused={lastFocused}, hovered={lastHovered}, mouse={lastMouseX},{lastMouseY} valid={mouseValid}, areas={lastAreas.Count}, delay={config.HideDelayMs}ms");
                Message($"chatEvents={chatMessagesSeen}, lastChatKind={lastChatKind} ({(ushort)lastChatKind}), lastChatAgeMs={chatAgeMs}, partyMessages={partyMessagesSeen}, lastPartyAgeMs={partyAgeMs}, pendingParty={pendingPartyReveals}, partyHoldWaitingForVisible={partyHoldAwaitingVisibleFrame}, partyHoldLeftMs={holdLeftMs:0}, activePartyHoldElapsedMs={activeHoldMs:0}, lastPartyHoldStartAgeMs={visibleSinceMs}, holdStarts={partyHoldStarts}, holdInterruptions={partyHoldInterruptions}, testPartyRequests={testPartyRequests}");
                Message($"lastPartyActualVisibleMs={lastCompletedPartyVisibleMs:0}, lastPartyTargetMs={lastCompletedPartyTargetMs:0}, lastPartyHideCause={lastPartyHideCause}, lastPartyHideAgeMs={lastDisappearanceAgeMs}, earlyPartyDisappearances={earlyPartyDisappearances}, observedPartyDisappearances={observedPartyDisappearances}, pluginPartyHides={pluginPartyHides}, outsidePartyHides={outsidePartyHides}, visibleChatPanels={lastSeenVisiblePanels}");
                Message($"partySource={lastPartySource}, lastCompletedPartySource={lastCompletedPartySource}, queuedPartySource={queuedPartySource}, framesUntilReveal={framesUntilReveal}, stableVisibleFrames={consecutivePartyVisibleFrames}, partyShowRetries={partyShowRetries}, realPartyReveals={realPartyReveals}, simulatedPartyReveals={simulatedPartyReveals}");
                Message($"lastShowCommandSucceeded={lastShowCommandSucceeded?.ToString() ?? "none"}, automaticHides={automaticHides}, lastAutomaticHideAgeMs={ownHideAgeMs}, externalReveals={externalRevealCount}, externalHides={externalHideCount}, lastExternalHideAgeMs={externalHideAgeMs}");
                Message($"enabledChannelMessages={enabledChannelMessagesSeen}, lastEnabledChannel={lastEnabledChannel}, queuedRevealChannel={queuedRevealChannel}, activeRevealChannel={activeRevealChannel}, lastCompletedRevealChannel={lastCompletedRevealChannel}, enabledChannels={EnabledChannelNames()}");
                foreach (var area in lastAreas)
                    Message($"{area.Key}: x={area.Value.X:0} y={area.Value.Y:0} w={area.Value.Width:0} h={area.Value.Height:0}");
                return;
            }
            default:
                Error("Commands: config | on | off | pin | unpin | toggle | testparty | status | calibrate | delay <ms> | padding <px> | channels | channel <name> on|off");
                return;
        }
    }

    // Ready Chat Log is a game action, not a physical-key state. Observe the native
    // chat input rather than the Enter key so remapped bindings work as expected.
    private static bool IsChatInputFocused(AddonChatLog* addon,
        out bool componentActive, out bool focusedNodeMatches, out bool gameTextInputActive)
    {
        componentActive = false;
        focusedNodeMatches = false;
        gameTextInputActive = false;
        if (addon == null || !addon->IsReady || addon->TextInput == null)
            return false;

        var input = addon->TextInput;
        componentActive = input->IsActive;

        // FFXIV can focus its native input before/without the component's
        // IsActive flag becoming reliable. Only use the global text-input flag
        // when the focused node belongs to THIS chat input, not another UI form.
        var stage = AtkStage.Instance();
        if (stage != null && stage->AtkInputManager != null)
        {
            gameTextInputActive = stage->AtkInputManager->IsTextInputActive;
            if (gameTextInputActive)
            {
                var focusNode = stage->GetFocus();
                if (focusNode != null)
                {
                    var expected = input->GetFocusNode();
                    focusedNodeMatches = focusNode == expected || input->IsOwnerNodeAncestorOf(focusNode);
                }
            }
        }

        return componentActive || (gameTextInputActive && focusedNodeMatches);
    }

    // ChatMessage is the FIRST-PASS event: unlike ChatMessageUnhandled it also
    // sees messages handled by other plugins. Read metadata only; never modify
    // or suppress the original message. The UI work happens in OnUpdate.
    private void OnChatMessage(IHandleableChatMessage message)
    {
        chatMessagesSeen++;
        lastChatKind = message.LogKind;
        lastAnyChatMessageUtc = DateTime.UtcNow;

        if (!config.Enabled || !IsRevealChannelEnabled(message.LogKind))
            return;

        // Every selected channel shares v9's existing, stabilized notification path.
        enabledChannelMessagesSeen++;
        lastEnabledChannel = message.LogKind;
        if (message.LogKind == XivChatType.Party || message.LogKind == XivChatType.CrossParty)
        {
            partyMessagesSeen++;
            lastPartyMessageUtc = lastAnyChatMessageUtc;
        }
        pendingPartyReveals++;
        queuedPartySource = "real";
        queuedRevealChannel = message.LogKind;
    }

    // If the HUD is temporarily unavailable, pause an already-running party
    // hold. The next visible chat frame starts a fresh full interval.
    private void DeferActivePartyHold(long tick)
    {
        if (partyHoldAwaitingVisibleFrame || HoldRunning(tick))
        {
            partyHoldAwaitingVisibleFrame = true;
            partyHoldEndTick = 0;
        }
        hasObservedDisplayedState = false; // UI may be rebuilt after a transition.
    }

    private void OnUpdate(IFramework framework)
    {
        DrainSettingsCommands();
        if (!config.Enabled)
            return;

        updateFrame++;
        var now = DateTime.UtcNow;
        var tick = ClockNow();
        if (GameGui.GameUiHidden)
        {
            DeferActivePartyHold(tick);
            return;
        }

        var chat = GameGui.GetAddonByName<AddonChatLog>("ChatLog");
        if (chat == null || !chat->IsReady || chat->RootNode == null)
        {
            DeferActivePartyHold(tick);
            initialized = false; // Recalibrate after login, logout or UI reload.
            lastAreas.Clear();
            return;
        }

        if (!initialized)
        {
            // Start visibly so bounds can be measured even if a previous macro hid chat.
            if (!SendVisibility(true)) return;
            initialized = true;
            lastActivityUtc = now;
        }

        // v2: SimpleTweaks toggles RootNode->IsVisible(), not chat->IsVisible.
        // FFXIV (including quest transitions) may reveal chat without /smartchat knowing.
        // Reconcile the last requested state with what is REALLY on screen.
        var actualRootVisible = chat->RootNode->IsVisible();
        // Root visibility alone is not proof that the ChatLog addon is on screen.
        var actuallyDisplayed = actualRootVisible && chat->IsVisible;
        lastSeenVisiblePanels = CountVisibleChatPanels();
        // Transition-based measurement: detects visible-to-hidden edges from the
        // game UI, even if a different component hid the chat window.
        if (hasObservedDisplayedState && wasActuallyDisplayed && !actuallyDisplayed)
            RecordPartyDisappearance(tick);
        wasActuallyDisplayed = actuallyDisplayed;
        hasObservedDisplayedState = true;
        if (actualRootVisible != requestedVisible)
        {
            if (actualRootVisible)
            {
                externalRevealCount++;
                // Give a fresh grace period after the game restores the chat window.
                lastActivityUtc = now;
            }
            else
            {
                externalHideCount++;
                lastExternalHideUtc = now;
            }
            requestedVisible = actualRootVisible;
        }

        // Consume pending party messages on the game thread, but do not begin
        // the countdown until the actual ChatLog root is visible. New messages
        // reset the hold even if an earlier message already opened chat.
        if (pendingPartyReveals > 0)
        {
            pendingPartyReveals = 0;
            partyHoldAwaitingVisibleFrame = true;
            partyHoldEndTick = 0;
            partyHoldStartTick = 0; // A new message starts a fresh measured interval.
            lastHideCommandTick = 0; // Ignore a hide command issued before this notification.
            lastActivityUtc = now;
            partyRevealReadyFrame = updateFrame + 2;
            consecutivePartyVisibleFrames = 0;
            lastPartySource = queuedPartySource;
            activeRevealChannel = queuedRevealChannel;
            queuedRevealChannel = XivChatType.None;
            if (lastPartySource == "real") realPartyReveals++;
            else if (lastPartySource == "simulated") simulatedPartyReveals++;
            queuedPartySource = "none";
        }

        // Another plugin may hide the root after our /chatvis show command.
        // Restore it instead of letting the notification silently disappear.
        // Also reset the timer, so time spent hidden is not counted as visible.
        if (!actuallyDisplayed && !partyHoldAwaitingVisibleFrame && HoldRunning(tick))
        {
            partyHoldAwaitingVisibleFrame = true;
            partyHoldEndTick = 0;
            partyHoldInterruptions++;
            // An external hide during the hold means the user did not see the
            // entire intended interval. Re-reveal, then restart the full hold.
            partyRevealReadyFrame = updateFrame + 1;
            consecutivePartyVisibleFrames = 0;
        }

        if (partyHoldAwaitingVisibleFrame && updateFrame >= partyRevealReadyFrame)
        {
            consecutivePartyVisibleFrames = actuallyDisplayed
                ? consecutivePartyVisibleFrames + 1 : 0;
            if (consecutivePartyVisibleFrames >= 2)
            {
                partyHoldAwaitingVisibleFrame = false;
                partyHoldStartTick = tick;
                partyHoldTargetMs = config.HideDelayMs;
                partyHoldEndTick = tick + DurationTicks(partyHoldTargetMs);
                lastPartyHoldStartUtc = now;
                lastActivityUtc = now;
                partyHoldStarts++;
            }
        }

        // Preserve previously measured bounds while hidden; refresh only when the root is visible.
        if (actualRootVisible)
            CaptureAreas();

        mouseValid = TryGetGameMouse(out lastMouseX, out lastMouseY);
        var hovered = false;
        if (mouseValid)
        {
            foreach (var region in lastAreas.Values)
            {
                if (!region.Contains(lastMouseX, lastMouseY, config.HoverPaddingPx)) continue;
                hovered = true;
                break;
            }
        }

        lastHovered = hovered;
        var focused = IsChatInputFocused(chat, out _, out _, out _);
        var justLostChatFocus = lastFocused && !focused;
        lastFocused = focused;
        // Restart the full delay after Enter sends a message or Esc cancels input.
        if (justLostChatFocus)
            lastActivityUtc = now;

        // If dragging starts over chat, keep it open even if cursor moves outside.
        var mouseDown = mouseValid && (GetAsyncKeyState(0x01) & 0x8000) != 0;
        if (hovered && mouseDown) draggingFromChat = true;
        if (!mouseDown) draggingFromChat = false;

        // Preserve chat while a context menu opened from it is active.
        var menu = GameGui.GetAddonByName<AtkUnitBase>("ContextMenu");
        var menuVisible = menu != null && menu->IsVisible;
        if (!menuVisible) contextMenuAttached = false;
        else if ((hovered || draggingFromChat || (now - lastActivityUtc).TotalMilliseconds < 350))
            contextMenuAttached = true;

        // Focus has absolute priority over hide timing. While Ready Chat Log is
        // active, NEVER evaluate the idle timeout. The cursor may be elsewhere.
        if (focused)
        {
            lastActivityUtc = now;
            if (!actualRootVisible && (now - lastShowAttemptUtc).TotalMilliseconds >= 200)
                SendVisibility(true);
            return;
        }

        var interactionActive = config.Pinned || hovered || draggingFromChat || contextMenuAttached;
        if (interactionActive) lastActivityUtc = now;

        // While waiting for the first confirmed visible frame, do not allow
        // the idle timer to hide chat. Once visible, use the full configured
        // delay. Other types of chat activity retain the existing rules.
        var partyHoldActive = partyHoldAwaitingVisibleFrame || HoldRunning(tick);
        if (partyHoldActive)
        {
            // Absolute priority: a notification must never enter the ordinary
            // idle-hide branch before its monotonic hold has expired.
            if (!actuallyDisplayed && updateFrame >= partyRevealReadyFrame &&
                (now - lastShowAttemptUtc).TotalMilliseconds >= 200)
            {
                if (SendVisibility(true)) partyShowRetries++;
            }
            return;
        }

        // The hold has ended. Preserve normal pinned/hover/drag behavior.
        if (interactionActive)
        {
            if (!actuallyDisplayed && (now - lastShowAttemptUtc).TotalMilliseconds >= 200)
                SendVisibility(true);
        }
        else if (actualRootVisible && (now - lastActivityUtc).TotalMilliseconds >= config.HideDelayMs)
        {
            if (SendVisibility(false))
            {
                lastAutomaticHideUtc = now;
                automaticHides++;
            }
        }
    }

    private void CaptureAreas()
    {
        foreach (var name in AddonNames)
        {
            var addon = GameGui.GetAddonByName<AtkUnitBase>(name);
            // /chatvis hides the ROOT NODE while the addon itself may remain visible.
            if (addon == null || !addon->IsReady || addon->RootNode == null || !addon->RootNode->IsVisible())
                continue;

            var w = addon->GetScaledWidth(true);
            var h = addon->GetScaledHeight(true);
            if (!float.IsFinite(w) || !float.IsFinite(h) || w < 45 || h < 25)
                continue;

            lastAreas[name] = new Area(addon->GetX(), addon->GetY(), w, h);
        }
    }

    private readonly record struct Area(float X, float Y, float Width, float Height)
    {
        public bool Contains(int mouseX, int mouseY, int pad) =>
            mouseX >= X - pad && mouseX <= X + Width + pad &&
            mouseY >= Y - pad && mouseY <= Y + Height + pad;
    }

    private static bool TryGetGameMouse(out int x, out int y)
    {
        x = y = 0;
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return false;
        GetWindowThreadProcessId(hwnd, out var processId);
        if (processId != (uint)Environment.ProcessId || !GetCursorPos(out var point))
            return false;
        if (!ScreenToClient(hwnd, ref point))
            return false;
        x = point.X;
        y = point.Y;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr hWnd, ref Point point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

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
