# Roadmap

What is open, in this order.

1. **Confirm the driver code on real hardware.** Reading and writing work on an RTX 5080 with two displays. Run the probe with `--test` on several GPUs and drivers, with one and with several displays. Switching windows, crashes and pausing are tested with the real driver. Unplugging a display and sleep are not.
2. **HDR.** Vibrance works on one display with HDR on. Results from other monitors are welcome, `--hold` of the probe makes it easy to see.
3. **The window and the tray card.** They open and pass their tests on a real PC. Use them for a while, with several monitors and scales. The program of the card takes about 0.6 seconds to start, so the agent starts it when the mouse gets to the tray icon.
4. **Numbers for the background process.** With the driver and two displays it needs 6.3 MB and no measurable CPU time. The budgets in `build.yml` could be tighter.
5. **Ask juv for a licence.** An issue in the original repository would be enough. Without an answer it stays a fork on GitHub.
6. **Signing.** Without a signature, SmartScreen warns about every new version. A certificate costs money, so this is still to be decided.

Not planned: AMD, resolution switching, gamma, brightness and contrast, an overlay.
