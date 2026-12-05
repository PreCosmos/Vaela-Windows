// SPDX-License-Identifier: GPL-2.0-or-later
// Vaela for Windows: an unofficial Windows port of Vaela (https://github.com/PreCosmos/Vaela).
using System.Reflection;
using System.Runtime.Versioning;

[assembly: AssemblyTitle("Vaela for Windows")]
[assembly: AssemblyProduct("Vaela for Windows")]
[assembly: AssemblyDescription("Mouse gestures, a radial menu, workspaces and Float / Auto Tiling / Scrollable layouts")]
[assembly: AssemblyCopyright("GPL-2.0-or-later. Unofficial port of Vaela by PreCosmos.")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
// Makes the runtime apply .NET 4.8 behaviour (per-monitor DPI in WPF and friends), not 4.0 quirks.
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
