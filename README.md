# SmartChatVisibility
[![Downloads](https://img.shields.io/github/downloads/tony-vn/SmartChatVisibility/total?color=brightgreen)](https://github.com/tony-vn/SmartChatVisibility/releases)

![Smart Chat Visibility in-game demo of the hover feature](assets/smartchatvisibility_demo.gif)

SmartChatVisibility is a XivLauncher/Dalamud plugin for Final Fantasy XIV that hides the chat window, allows users to configure what incoming messages should prompt the chat to show, and set a delay for when it should disappear. The plugin also allows users to hover their mouse over the chat window to make it appear.

It's made with the intention of providing a more immersive gameplay experience by de-cluttering a part of the UI.

I recommend using the plugin with another Dalamud plugin, HUD Manager, to hide the hotbar and job gauge to further reduce the amount of UI visible on screen, only showing them when it's needed.

## Dependencies
- SimpleTweaks
  - Enable Hide Chat in SimpleTweaks and keep its default /chatvis command.
  - Keep Hide Chat Automatically disabled.
  
## Configurable Settings

<img alt="SmartChatVisibility configuration window showing its settings" src="assets/screenshots/settings.png" />

### Chat Visibility
- **Automatic Hiding** - Automatically hide the chat window when inactive.
- **Pin Chat Open** - Keep the chat window permanently visible until unpinned.
- **Hide Delay** - Customize how long chat remains visible after activity (100–10,000 ms).
- **Hover Padding** - Adjust the mouse detection area surrounding the chat window (0–60 pixels).

### Chat Channel Notifications
Choose which chat channels automatically reveal the chat window when a message is sent or received:
- Say
- Yell
- Shout
- Party
- Cross-world Party
- Alliance
- Tell (Incoming)
- Tell (Outgoing)
- Free Company
- Novice Network
- PvP Team
- Linkshells (1–8, individually configurable)
- Cross-world Linkshells (1–8, individually configurable)

## Plugin Conflicts
Any plugins that replace the native chat window, or modifies its underlying UI structure.
