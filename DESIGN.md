---
version: 1
name: vibranceGUI
description: |
  A small Windows utility that makes games look more vivid. Colour is the subject of the app, so the interface itself has none: white or slate panels, ink text, no accent colour. All colour comes from two places that explain the setting, a rendered test picture with a comparison line and a scale with one mark per percent that gets more colourful to the right.

colors-light:
  panel: "#FFFFFF"
  ink: "#17212B"
  ink2: "#34424F"
  mute: "#5B6A78"
  line: "#E4E9EE"
  fill: "#EDF1F5"
  fill-hover: "#E2E8EE"
  off: "#8D9BA8"
  rest: "#DDE3E9"
  on-picture: "#13202C"

colors-dark:
  panel: "#141B23"
  ink: "#F2F5F8"
  ink2: "#CFD8E0"
  mute: "#94A3B1"
  line: "#26313C"
  fill: "#222C37"
  fill-hover: "#2C3845"
  off: "#4A5967"
  rest: "#2B3743"
  on-picture: "#F2F5F8"

typography:
  family: Instrument Sans (SIL OFL, shipped with the app), Segoe UI as fallback
  level: { size: 64, weight: 500, numerals: tabular }
  level-unit: { size: 30, weight: 500, color: mute }
  first-start-title: { size: 28, weight: 600, line-height: 32 }
  sheet-title: { size: 26, weight: 600 }
  body: { size: 15, weight: 400 }
  action: { size: 15, weight: 500 }
  detail: { size: 13, weight: 400, color: mute }

rounded: { window: 8, field: 10, message: 10, button: full, switch: full }

sizes:
  window: 960 x 660
  picture: 960 x 412
  sheet: 500 wide
  title-bar: 48
  button: 40 high
  scale: marks 5 x 34, current mark 5 x 60
  margin: 24, in sheets 32
---

# vibranceGUI

## Idea

The user cannot judge a number like "85 %". So the window answers the question before it is asked: this is how it looks now, this is how it will look. The test picture takes almost two thirds of the window. Everything else stays quiet.

## Colour

- The interface has no accent colour. The most important action is ink on panel, inverted.
- Colour appears only in the test picture, on the scale and in the app icon.
- State is never shown by colour alone. The selected tab is filled, a switch moves its knob, "playing" is a word.
- Text has a contrast of at least 4.5 : 1. `tests/VibranceGui.App.Tests` checks it.

## The test picture

Matte shapes in red, orange, yellow, green, teal, blue, purple and pink, plus a skin tone, an off-white and a white ball. The neutral ones matter: they show that vibrance leaves grey alone. There is a light and a dark version with the same shapes, so nothing jumps when the look changes. Both were rendered for this project and contain no third party material.

The left side is the picture as it is, because the display already shows the window at the desktop level. The right side adds only the difference to the game's level (`PictureMath.Relative`). The strength is an estimate, since NVIDIA does not document the curve. "Try it on this display" sets the real level for three seconds. While that runs, both sides are unchanged.

## The scale

One mark per percent from 50 to 100. Marks below the level run from grey through blue, green and yellow to red, and their colourfulness grows with the percentage (OKLCH, chroma 0.012 to 0.18). Marks above the level are neutral. The current mark is taller and ink coloured. It behaves like a slider: drag, click, wheel, arrow keys, page keys, home, end.

## Layout

- Picture on top with the title bar over it. Pause and Settings apply to the whole app, so they are up there.
- Below it one selection: Desktop, up to four games, then the rest behind "7 more". The selected game is always visible.
- The third row belongs to the selection: one switch on the left, "Try it on this display" on the right.
- Adding, the list of games and the settings slide in from the right over the window. One at a time, Escape closes.
- Without games there is no empty table. The panel then asks for the first game and offers what is running.

## Motion

Only in answer to an action. The sheet takes 220 ms. Nothing moves if Windows has animations turned off. Nothing moves on its own.

## Words

- English, sentence case, no exclamation marks.
- Say what happens: "Only on the display the game runs on", not "Affect primary monitor only".
- A button keeps its name through the flow: "Add" becomes "Added".
- Errors name the cause and the next step.
- Say "level" or "vibrance", never "DVC".

## Do not

- No second typeface, no monospace for file names.
- No gradients, glows, glass or shadows as decoration. The shadow under the handle of the comparison line is there so it stays visible on white.
- No cards inside the panel. Lists are rows with a thin line.
- No overlay over a game, ever. That is a rule for anti-cheat, not for looks.
- No logos of games.

## Cost

The window is its own process and ends when it is closed. It may use memory for the picture, the background process may not. See `README.md`.
