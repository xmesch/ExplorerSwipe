# ExplorerSwipe

Go back and forward between folders in Windows File Explorer with a two-finger touchpad swipe, just like in a web browser. It also goes back in Windows Settings.

![Animation: swiping right with two fingers goes back a folder, swiping left goes forward](demo.gif)

| Gesture (cursor over the window) | Action |
| --- | --- |
| Two fingers **right** | Back |
| Two fingers **left** | Forward (File Explorer only) |

A single small executable: no installer, no admin rights, no network access.

## Requirements

64-bit Windows 10 or 11 and a precision touchpad. Developed and tested on Windows 11.

## Getting started

1. Download `ExplorerSwipe.exe` from the [latest release](https://github.com/xmesch/ExplorerSwipe/releases/latest), or build it yourself (see below). The executable is not code-signed, so Windows SmartScreen may show a warning.
2. Put it in a folder you plan to keep, then double-click it. A blue icon appears near the clock, possibly behind the `^` arrow.
3. Right-click the icon to change the options:

- **Enabled**: pause or resume the gestures
- **Reverse direction**: swap back and forward
- **Sensitivity**: swipe length (10, 16 or 26 mm)
- **Start with Windows**
- **Hide icon**: keep running with no icon, even after a restart. To bring it back, open `ExplorerSwipe.exe` again
- **Exit**

Settings are stored in `ExplorerSwipe.ini`, next to the executable. If you move the folder, turn on "Start with Windows" again.

## Behavior

- One navigation per swipe: lift your fingers to go again.
- If the view can scroll horizontally in that direction, the swipe scrolls instead. Once you reach the edge, it navigates.
- Vertical scrolling, pinching and three or four finger gestures are left alone.
- It works in File Explorer and Windows Settings, not in "Open" and "Save as" dialogs.
- Windows Settings has no "forward" command, so there only the back swipe does something.

## Building

Run `build.cmd`. It uses the C# compiler included with Windows, so there is nothing to install.

## Troubleshooting

Run these from Command Prompt:

- `ExplorerSwipe.exe --log` writes every recognized swipe to `ExplorerSwipe.log` (exit any running copy first)
- `ExplorerSwipe.exe --selftest | more` tests the gesture recognizer
- `ExplorerSwipe.exe --info | more` shows the detected touchpad

## Uninstalling

Turn off "Start with Windows", choose "Exit", then delete the folder.

## How it works

ExplorerSwipe reads finger positions from the touchpad through Raw Input (HID), recognizes the swipe and sends the window a click of the mouse "back" or "forward" side button.

## License

[MIT](LICENSE)
