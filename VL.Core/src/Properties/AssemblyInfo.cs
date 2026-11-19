using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// All the general informaton including the version info is generated during build
// and can be found in AssemblyInfo.generated.cs
// In order to change the version info look into public-vl/VL.Build/VL.props

// This sets the default COM visibility of types in the assembly to invisible.
// If you need to expose a type to COM, use [ComVisible(true)] on that type.
[assembly: ComVisible(false)]
[assembly: InternalsVisibleTo("VL.AppServices")]
[assembly: InternalsVisibleTo("VL.Lang")]
[assembly: InternalsVisibleTo("VL.HDE")]
[assembly: InternalsVisibleTo("VL.UI.Core")]
[assembly: InternalsVisibleTo("VL.UI.Forms")]
[assembly: InternalsVisibleTo("VL.UI.PatchEditor")]
[assembly: InternalsVisibleTo("VL.UI.PatchEditor.Utils")]
[assembly: InternalsVisibleTo("VL.TestLib")]
[assembly: InternalsVisibleTo("VL.TestFramework")]
[assembly: InternalsVisibleTo("VL.Core.Tests")]
[assembly: InternalsVisibleTo("VL.Lang.Tests")]
[assembly: InternalsVisibleTo("VL.CoreLib")]
[assembly: InternalsVisibleTo("VL.Core.Skia")]
[assembly: InternalsVisibleTo("VL.Skia")]
[assembly: InternalsVisibleTo("VL.ImGui")]
[assembly: InternalsVisibleTo("VL.Stride.Runtime")]
[assembly: InternalsVisibleTo("VL.Stride.Runtime.Tests")]
[assembly: InternalsVisibleTo("VL.Serialization.FSPickler")]
[assembly: InternalsVisibleTo("vvvv")]

[assembly: AssemblyMetadata("BugFix.VideoSourceToImage.FrameReleaseIssue", "Fixed")]