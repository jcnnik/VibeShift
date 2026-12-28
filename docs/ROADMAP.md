# Roadmap

What is missing before a first release, in this order.

1. **Confirm the driver code on real hardware.** Reading and writing work on an RTX 5080 with two displays. Run the probe with `--test` on several GPUs and drivers, with one and with several displays. Then play, switch windows, unplug a display and let the PC sleep.
2. **HDR.** Find out with `--hold` whether digital vibrance changes the picture at all while HDR is on. If not, the window should say so for displays with HDR.
3. **The window and the tray card.** They open and pass their tests on a real PC. Use them for a while, with several monitors and scales. The program of the card takes about 0.6 seconds to start, so the agent starts it when the mouse gets to the tray icon.
4. **Numbers for the background process.** Without a real display it needs 3.8 MB and no measurable CPU time. Measure it with the driver, then tighten the budgets in `build.yml`.
5. **Ask juv for a licence.** An issue in the original repository would be enough. Without an answer it stays a fork on GitHub.
6. **Signing.** Without a signature, SmartScreen warns about every new version. A certificate costs money, so decide this before the release.
7. **Release** with checksums. The window can point out new versions, but installs nothing by itself.

Not planned: AMD, resolution switching, gamma, brightness and contrast, an overlay.
