using System;
using Dalamud.Game.Text;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace SmartChatVisibility;

public sealed unsafe partial class Plugin
{
	private const string CommandName = "/smartchat";
	
	private void Message(string value) => Chat.Print(value, "SmartChat");
	
    private void Error(string value) => Chat.PrintError(value, "SmartChat");
	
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
}