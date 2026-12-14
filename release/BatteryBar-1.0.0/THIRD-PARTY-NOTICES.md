# Third-party notices

This application is self-contained: it does not bundle any third-party
libraries, browser runtime, or code from other projects. The panel is drawn
natively with the .NET Framework Windows Forms / GDI+ libraries that ship with
Windows, and the taskbar strip uses the standard Windows layered-window API.

The HID++ 2.0 and CHERRY battery query behaviour implemented in
`src/BatteryBar/HidProviders.cs` was informed by the public Linux kernel HID++
driver documentation and the HID++ 2.0 specification. The CHERRY query format
was cross-checked against the public `cherry-battery-state` project. No source
code from those projects is bundled here.
