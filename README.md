# VibeShift

More colour in your games, and only there.

VibeShift raises the digital vibrance of your NVIDIA GPU while a game has focus and puts it back when you leave. Each game has its own level, and by default only the display the game is on changes.

Made with love by Verix. Based on [vibranceGUI by juv](https://github.com/juv/vibranceGUI): the idea and the code it grew from are the work of juv / juvlarN and the [contributors](https://github.com/juv/vibranceGUI/graphs/contributors) of the original. VibeShift has a new code base, a new window and a name of its own, so please do not report its problems there.

> **Status:** new. The tests pass on Windows, and on one PC with an RTX 5080 the probe has changed the level of two displays, read it back and restored it. It also works there on a display with HDR on. Other GPUs and drivers have not been tried so far. If you try it, please run the [probe](#probe) first.

<p>
  <img src="docs/design/window.png" width="66%" alt="The window: a neon street at night, split into the desktop and the game level, above a number and a scale from 0 to 100 percent">
  <img src="docs/design/card-list.png" width="32%" alt="The tray card with the list of games unfolded">
</p>

The real window and the real tray card, with invented games. In use, each game has its icon and the colours of that icon.

## Requirements

- Windows 10 or 11, x64
- An NVIDIA GPU, with the display connected to it

AMD is not supported. If you need it, or a different resolution for each game, use the original.

## Download

Take `VibeShift-win-x64.zip` from the [latest release](https://github.com/jcnnik/VibeShift/releases/latest), unpack all files into one folder and start `VibeShift.exe`. If you have the .NET 10 Desktop Runtime, the package with `needs-dotnet-10` in its name does the same and is much smaller. The files are not signed, so Windows SmartScreen may warn at the first start.

### Updates

While the window or the tray card is open, it asks GitHub for the latest release, at most every six hours. Nothing about you or your games is sent. A new version is only installed when you click "Update". The download has to match the checksum that GitHub shows for it. The agent in the background never uses the network.

## How it works

Two programs share the work:

- `VibeShift.Agent.exe` runs in the background with an icon next to the clock. It recognizes games and sets the level.
- `VibeShift.exe` is the window, and also the small card that opens with a click on the tray icon. It is a separate program that ends when you close the window, so it uses nothing in the background. For the card it starts when the mouse gets to the tray icon, so that the card opens quickly. It then waits hidden, with about 110 MB, and ends a minute after you last used the card, or after ten seconds if you do not click. It talks to the agent through a local pipe that no other user can access.

The agent does not check anything at regular intervals. It sleeps until Windows reports that another window came to the front, that the displays changed, or that you clicked something. It writes to the driver only if a level really has to change. It reads from it at the start, after the displays changed or the PC woke up, when a game gets focus and right before every change. If the driver does not answer, it tries again a limited number of times.

Good to know:

- 0% is the normal picture and 100% is as much colour as the driver can add. The NVIDIA Control Panel, the original vibranceGUI and the probe call the same two points 50% and 100%, so 50% here is 75% there.
- Without a fixed desktop level, each display goes back to exactly what it had before the game.
- If the agent is killed while a game is active, it repairs the level at its next start.
- A game that moves to another display is followed when you finish dragging it, when it gets focus again and once three seconds after it came to the front. Moving it later with Win+Shift+Arrow alone is not noticed.
- Two games whose programs have the same file name cannot be told apart.

Settings are in `%APPDATA%\VibeShift`.

### Coming from vibranceGUI

VibeShift takes over your games and levels at the first start, and the files of vibranceGUI stay as they are. Only one of the two can run at a time. If vibranceGUI is running, the window offers to close it. If Windows still starts vibranceGUI, the window offers to start VibeShift in its place. Versions 3.0.0 and 3.0.1 in this repository are VibeShift under its first name.

## What is different from vibranceGUI

- .NET 10 and x64 instead of .NET Framework 4.0 and x86
- Talks to `nvapi64.dll` of the installed driver directly, instead of through a DLL without source code
- One event per focus change. Version 2.5.0 also reacted to every mouse click
- Works on PCs that have an AMD and an NVIDIA driver installed
- Restores each display separately, and also after a crash
- A new window that shows a comparison of the desktop and the game level, and a card at the tray icon, see [DESIGN.md](DESIGN.md)
- No AMD, and no changes of resolution, gamma, brightness or contrast

## Anti-cheat

Nobody can promise how an anti-cheat reacts, and Riot does not publish a list of allowed programs. What can be said is what this program does and what it does not do.

It asks Windows which window is in front, which program that window belongs to and which display it is on. The name of the program comes from the process list of Windows, without opening the process. The level is set in the driver, for the whole display, with the functions that the driver has for it.

It does not

- open the process of a game, or read or change its memory,
- load anything into other processes, or draw over them,
- listen to the keyboard or mouse. The pause hotkey is registered with Windows, which reports only that one combination,
- install a driver or a service, or ask for administrator rights,
- hide what it is: no packer, no obfuscation.

A [test](tests/VibeShift.Tests/SourceTests.cs) looks for the functions that would break these rules.

## Probe

`VibeShift.Probe.exe` shows what your driver supports. It changes nothing unless you ask for it. If you do, VibeShift must not be running at the same time.

```powershell
VibeShift.Probe                    # displays, HDR and vibrance range
VibeShift.Probe --test             # one step up, read it back, restore
VibeShift.Probe --hold 100 10      # 100 percent for 10 seconds, to judge by eye
```

The last one is there for HDR. It works on the one HDR monitor that was tried. Elsewhere the driver could accept a level in HDR without changing the picture, and only your eyes can tell. Results are welcome as an issue.

If a level has no effect at all, see whether "Override to reference mode" is switched on in the colour settings of the NVIDIA Control Panel.

## Build

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The agent and the probe are compiled to native code, which also takes the C++ build tools of Visual Studio.

```powershell
dotnet run --project tests/VibeShift.Tests                      # tests
dotnet publish src/VibeShift.Agent -c Release -r win-x64 -o out
dotnet publish src/VibeShift.App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o out
```

Everything but the window also compiles on Linux. The tests run there too; those that need Windows are skipped. `tests/VibeShift.App.Snapshots` opens the real window with invented data and saves a picture of every state, for which it needs Windows.

| Folder | Content |
| --- | --- |
| `src/VibeShift.Core` | All decisions: settings, which display gets which level, answers to the window |
| `src/VibeShift.Windows` | Driver, focus changes, displays, pipe |
| `src/VibeShift.Agent` | The background process: message loop and tray icon |
| `src/VibeShift.App` | The window and the tray card |
| `src/VibeShift.Ipc` | What agent and window say to each other |
| `tools/VibeShift.Probe` | The probe |

### Measuring the background process

```powershell
.\tools\measure-idle.ps1
```

This compares memory, CPU time and context switches of the running agent over one minute. The build on GitHub does the same with a display that only exists in memory. It fails if the agent uses more than 20 MB of private memory or 50 ms of CPU time in that minute. On a PC with Windows 11, an RTX 5080 and two displays it was 6.3 MB and no measurable CPU time. The summary of each build shows its numbers.

## Licence

The fonts Instrument Sans and Tilt Neon in `src/VibeShift.App/Assets/Fonts` are under the SIL Open Font License, see the files next to them. The picture of the street and the icon were made for this project.

The original repository does not contain a licence. Its authors therefore keep all rights to their code. GitHub's terms allow everyone to look at it and to fork it on GitHub, but they do not grant the right to publish modified versions elsewhere. A fork cannot change that, so this repository has no licence file either.

Not affiliated with NVIDIA, Riot Games or any other company named here.
