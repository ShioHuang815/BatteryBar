# Third-party notices

This application bundles the following Microsoft redistributable files from
the Microsoft.Web.WebView2 NuGet package (version 1.0.4370.26):

- `Microsoft.Web.WebView2.Core.dll`
- `Microsoft.Web.WebView2.WinForms.dll`
- `WebView2Loader.dll`

Microsoft Edge WebView2 and its SDK are products of Microsoft Corporation and
are subject to Microsoft's license terms. The WebView2 Runtime itself is
installed separately by Windows and is not bundled by this project.

The Logitech HID++ 2.0 battery feature behavior implemented in
`src/BatteryBar/HidProviders.cs` was informed by the public Linux kernel
HID++ driver documentation and the HID++ 2.0 specification. The CHERRY query
format was cross-checked against the public `cherry-battery-state` project.
No source code from those projects is bundled here.
