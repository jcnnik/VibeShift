The first release of this fork. It is a new application on .NET 10 that keeps the idea of the original vibranceGUI.

**Which file?**

- `vibranceGUI-win-x64.zip` works everywhere and is the right one if you are not sure.
- `vibranceGUI-win-x64-needs-dotnet-10.zip` is much smaller and needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

Unpack all files into one folder and start `vibranceGUI.exe`.

**What it does**

- Each game has its own vibrance level. By default only the display the game is on changes, and it goes back when you leave the game.
- Levels go from 0% to 100%. 0% is the normal picture and 100% is as much colour as the driver can add. The original and NVIDIA start their scale at 50%.
- A small agent runs in the background. In the test on GitHub it may use at most 20 MB.
- If the original vibranceGUI is running or starts with Windows, the window offers to take over. Its games and levels are taken over as well.
- New versions show up in the window and in the tray card, and one click installs them.

**Good to know**

- It needs an NVIDIA GPU and Windows 10 or 11. AMD, resolutions, gamma, brightness and contrast are not supported.
- So far it has been tried on one PC with an RTX 5080 and two displays, one of them with HDR on.
- The files are not signed, so Windows SmartScreen may warn at the first start.
