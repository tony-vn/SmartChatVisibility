using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace SmartChatVisibility;

public sealed unsafe partial class Plugin
{
	private static readonly string[] AddonNames =
    {
        "ChatLog", "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3"
    };
	private readonly Dictionary<string, Area> lastAreas = new();
	private bool contextMenuAttached;
	private bool draggingFromChat;
    private bool lastFocused;
    private bool lastHovered;
    private int lastMouseX;
    private int lastMouseY;
    private bool mouseValid;
	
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
}