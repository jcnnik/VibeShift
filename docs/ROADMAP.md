# Roadmap

What is missing before a first release, in this order.

1. **Confirm the driver code on real hardware.** Run the probe with `--test` on several GPUs and drivers, with one and with several displays. Then play, switch windows, unplug a display and let the PC sleep.
2. **HDR.** Find out with `--hold` whether digital vibrance changes the picture at all while HDR is on. If not, the window should say so for displays with HDR.
3. **The window.** It is written, but has not been opened on a real PC yet. Look at the pictures from the first build on GitHub, then use it for a while.
4. **Numbers for the background process.** Read them from the first builds on GitHub, compare them with a real PC, and tighten the budgets in `build.yml` accordingly.
5. **Ask juv for a licence.** An issue in the original repository would be enough. Without an answer it stays a fork on GitHub.
6. **Signing.** Without a signature, SmartScreen warns about every new version. A certificate costs money, so decide this before the release.
7. **Release** with checksums. The window can point out new versions, but installs nothing by itself.

Not planned: AMD, resolution switching, gamma, brightness and contrast, an overlay.
