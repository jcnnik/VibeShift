---
version: 2
name: VibeShift
description: |
  A small Windows utility that makes games look more vivid. The window is a street at night. Its neon signs show what more colour does to a picture, and the level itself is a neon sign as well. Everything around them is calm. Dark only.

colors:
  night: "#07060F"
  panel: "#110E22"
  ink: "#F5F3FF"
  mute: "#B3AFCF"
  on-ink: "#0C0A1A"
  line: white at 12 percent
  hover: white at 10 percent
  dead-sign: "#77729A"
  running: "#7DFFB4"
  desktop: ["#9DB8FF", "#6A6DFF"]
  game: two colours from the icon of its .exe file

typography:
  neon: Tilt Neon (SIL OFL, shipped with the app), for levels and the first start
  text: Instrument Sans (SIL OFL, shipped with the app), Segoe UI as fallback
  level: { window: 100, card: 72 }
  game-name: { size: 24, weight: 600 }
  sheet-title: { size: 24, weight: 600 }
  body: { size: 15, weight: 400 }
  detail: { size: 13, weight: 400, color: mute }

rounded: { card: 16, sheet: 16, menu: 14, tile: 14, field: 12, row: 10, button: full }

sizes:
  window: 1000 x 660
  tile: 134 x 84
  sheet: 440 wide, 12 from the edge
  tray-card: 372 wide
  scale: 51 tubes, 7 wide, 14 to 76 high (tray card 4 wide, 8 to 46 high)
---

# VibeShift

## Idea

The user cannot judge a number like "70 %". So the window shows it: the street has the colours of the desktop on the left of the line and those of the game on the right. While paused, the lights are off.

## Colour

- Each game has two colours, a main one and a second one. They come from its icon, see `PictureMath.Accents`. Games without a colourful icon get a fixed pair that depends on their name.
- The main colour is used for the light of the number, the end of the scale, the selected tile and switches. The logo keeps its own colours: a V, grey for the desktop on the left and orange to violet for the game on the right. The scale starts with the second colour.
- State is never shown by colour alone. A paused window says "Paused", a running game says "Running now".
- Text has a contrast of at least 4.5 : 1. `tests/VibeShift.App.Tests` checks it.

## The picture

A street that was modelled and rendered for this project, without third party material. The display already shows the window at the desktop level, so the right side adds only the difference to the level of the game (`PictureMath.Relative`). The strength is an estimate, since NVIDIA does not document the curve. "Try it for 3 seconds" sets the real level.

## Layout

- The picture fills the window and fades into the night at the bottom, where the controls are.
- One selection at a time: name, number, scale. The tiles below choose it and show an icon, a name and a level, nothing else.
- Rare actions are in the menu with the three dots. Pause and settings apply to the whole app, so they are in the title bar.
- Adding a game and the settings slide in from the right. Escape closes them.
- Messages are in a bar below the title bar. Without a connection to the background process there is nothing else to show, so the problem takes the place of the controls, with one button.
- A new version is a message in the window and a line at the bottom of the tray card. It never installs itself.
- Without games there is no empty list. The street is dark, and the window asks for the first game. Below that are the switches for the start with Windows and for the Start menu, both off. The same two are in the settings, and neither changes the other.

## The tray card

A left click on the tray icon opens it, a right click shows the menu. It has the picture, the number, the scale, pause and a button for the window. "All games" unfolds the list. It disappears as soon as it loses the focus and never stays on top of other windows. If the icon is in the menu with the hidden icons, that menu closes as soon as the card is there.

## Motion

- The number fades in briefly when another game is selected and when pause changes. Nothing flickers.
- The picture stands still.
- Nothing takes longer than 0.2 seconds, and everything reacts at once.
- Nothing moves if Windows has animations turned off.

## Words

- Levels go from 0 % (the normal picture) to 100 %. The scale of NVIDIA, which starts at 50 %, stays inside of the program and in the probe.
- English, sentence case, no exclamation marks.
- Say what happens: "Only on the game's display", not "Affect primary monitor only".
- Errors name the cause and the next step.
- Say "level" or "vibrance", never "DVC".

## Do not

- No light mode.
- No second number for the same thing, no labels for what is obvious. The number and the end of the scale have a small glow. Cards, tiles, switches and lines have none.
- No overlay over a game, ever. That is a rule for anti-cheat, not for looks.
- No logos of games other than the icon in their own .exe file.

## Cost

The window and the tray card are the same program. It runs while one of them is open. For the card it starts as soon as the mouse gets to the tray icon, and it stays hidden for a minute after the card was used, or for ten seconds if nobody clicks. So the card is there right after the click. The background process has no user interface apart from its icon and menu.
