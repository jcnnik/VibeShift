A round of careful testing on a real PC. If you have version 3.0.0, click "Update" in the window.

**Better**

- A game gets its colours as soon as it comes to the front. Before, there was a wait of 0.15 seconds.
- A game that moves to another display while it starts is followed.

**Fixed**

- If the PC or the program crashed while a level was being changed, a display could keep the level of the game.
- An update that is interrupted is repaired at the next start, and the window stays open until an update is finished.
- A level that was changed without a connection to the background process could end up at another game.
- Settings that could not be saved are tried again when the program ends.
- The Tab key no longer gets lost in the closed list of the tray card.
- All files now have complete version information.

**Which file for a new installation?**

- `vibranceGUI-win-x64.zip` works everywhere and is the right one if you are not sure.
- `vibranceGUI-win-x64-needs-dotnet-10.zip` is much smaller and needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

Unpack all files into one folder and start `vibranceGUI.exe`. The files are not signed, so Windows SmartScreen may warn at the first start.
