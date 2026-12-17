# Third-party notices

MacDock currently ships **no third-party runtime libraries**; the application project has no `PackageReference`.

Earlier versions used the components below. They were removed together with the menu-bar, genie and taskbar-guard code:

| Component | Earlier use | Licence |
| --- | --- | --- |
| [ManagedShell](https://github.com/cairoshell/ManagedShell) 0.0.374 | Notification-area tray host and legacy AppBar relay | Apache-2.0 |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) 3.8.3 | GPU genie window animation | MIT |

Build tooling only (not shipped as a runtime library): [Inno Setup](https://jrsoftware.org/isinfo.php) 7 for the installer, and the xUnit test packages listed in the test project.

The icon (including the original solid-paper new-file icon generated from `art/newfile*.svg`), the wallpaper used in the screenshots and every other graphic in this repository are original artwork.
MacDock is an independent project and is not affiliated with, endorsed by, or sponsored by Apple Inc. or Microsoft.
macOS and Dock are trademarks of Apple Inc.; Windows is a trademark of Microsoft.
