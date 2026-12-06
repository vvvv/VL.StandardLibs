using NUnit.Framework;
using VL.Core;
using VL.Core.Diagnostics;
using VL.Stride.Rendering;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// A shader file name which exists in more than one visible shaders folder: the nodes made from those files (and from files which inherit them) carry a warning
/// which names the files and the one Stride compiles, whichever folder was made visible first.
/// </summary>
[TestFixture]
public class ShaderCollisionWarningTests : StrideTestFixture
{
    static string File(string folder, string shader) => Path.Combine(ShaderFolders.Folder(folder), "shaders", shader + ".sdsl");

    static IReadOnlyList<Message> Warnings(IVLNodeDescription node) => node.Messages.Where(m => m.Type == MessageType.Warning).ToList();

    /// <summary>The four kinds of shader nodes of a pair of folders: ShaderFX, TextureFX (shader and node), DrawFX and ComputeFX.</summary>
    static IEnumerable<IVLNodeDescription> NodesOfPair(string folder, string prefix) =>
        ShaderFolders.GetNodes(ShaderFolders.Folder(folder)).Where(n => n.Name.StartsWith(prefix));

    [TestCase("a", "one", "two", TestName = "FirstFolderVisibleFirst")]
    [TestCase("b", "two", "one", TestName = "SecondFolderVisibleFirst")]
    public void SameFileNameInTwoFolders_AllKindsOfNodesWarn_WhicheverFolderCameFirst(string pair, string visibleFirst, string visibleSecond)
    {
        var prefix = "Collision" + pair.ToUpperInvariant();
        var first = $"collisions/order/{pair}/{visibleFirst}";
        var second = $"collisions/order/{pair}/{visibleSecond}";

        // Built while the other folder is not visible yet: no warning
        ShaderFolders.MakeVisible(ShaderFolders.Folder(first));
        var before = NodesOfPair(first, prefix).ToList();
        Assert.That(before.Count, Is.EqualTo(5), "ShaderFX, TextureFX shader and node, DrawFX, ComputeFX");
        Assert.That(before.SelectMany(Warnings), Is.Empty);

        var invalidated = new HashSet<IVLNodeDescription>();
        using var subscriptions = new System.Reactive.Disposables.CompositeDisposable(before.Select(n => n.Invalidated.Subscribe(_ => invalidated.Add(n))));

        // The second folder becomes visible: every description which has a file of that name needs to be built again
        ShaderFolders.MakeVisible(ShaderFolders.Folder(second));
        Assert.That(invalidated, Is.EquivalentTo(before));

        // The nodes of both folders name both folders and the file Stride compiles, which is the one of the folder which came first.
        // The nodes of the folder which came second also say that they were not made from that file.
        foreach (var folder in new[] { first, second })
        {
            var nodes = NodesOfPair(folder, prefix).ToList();
            Assert.That(nodes.Count, Is.EqualTo(5));
            foreach (var node in nodes)
            {
                Assert.That(node.Messages.Where(m => m.Type == MessageType.Error), Is.Empty, node.Name);
                var warning = Warnings(node).Single().Text;
                Assert.That(warning, Does.Contain(ShaderFolders.Folder(first)).IgnoreCase, node.Name);
                Assert.That(warning, Does.Contain(ShaderFolders.Folder(second)).IgnoreCase, node.Name);
                Assert.That(warning, Does.Contain("Stride compiles the one in " + ShaderFolders.Folder(first)).IgnoreCase, node.Name);
                if (folder == second)
                    Assert.That(warning, Does.Contain("This node was made from " + ShaderFolders.Folder(second)).IgnoreCase, node.Name);
                else
                    Assert.That(warning, Does.Not.Contain("This node was made from"), node.Name);
            }
        }
    }

    [Test]
    public void NodeWithAnInheritedShaderWhichExistsTwice_WarnsAboutTheBase_AndUniqueNodesDoNot()
    {
        ShaderFolders.MakeVisible(ShaderFolders.Folder("collisions/base/one"));
        ShaderFolders.MakeVisible(ShaderFolders.Folder("collisions/base/two"));

        var nodes = ShaderFolders.GetNodes(ShaderFolders.Folder("collisions/base/one"));

        var user = Warnings(nodes.Single(n => n.Name == "CollisionBaseUser")).Single().Text;
        Assert.That(user, Does.StartWith("The base shader CollisionBaseA exists in 2 visible shader folders"));
        Assert.That(user, Does.Contain(File("collisions/base/one", "CollisionBaseA")).IgnoreCase.And.Contain(File("collisions/base/two", "CollisionBaseA")).IgnoreCase);
        Assert.That(Warnings(nodes.Single(n => n.Name == "CollisionUnique")), Is.Empty);
    }

    [Test]
    public void ShadersOfTheTestProject_WithUniqueNames_HaveNoWarning()
    {
        var nodes = ShaderFolders.GetNodes(AppContext.BaseDirectory).Where(n => n.Name.StartsWith("ShaderFXFloat4")).ToList();
        Assert.That(nodes, Is.Not.Empty);
        Assert.That(nodes.SelectMany(Warnings), Is.Empty);
    }

    /// <summary>
    /// The shaders folders of the standard libraries (packages and help folders) are visible at the same time in a patch: none of their shader files may share a name.
    /// Otherwise every user of a library would see the warning.
    /// </summary>
    [Test]
    public void ShaderFoldersOfTheStandardLibraries_HaveNoCollisions()
    {
        var root = FindStandardLibsRoot();
        var shaderFolders = Directory.EnumerateDirectories(root, "shaders", SearchOption.AllDirectories)
            .Where(d => !d.Substring(root.Length).Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin" or "tests"))
            .ToList();
        Assert.That(shaderFolders, Is.Not.Empty);

        foreach (var shaderFolder in shaderFolders)
            ShaderFolders.MakeVisible(Path.GetDirectoryName(shaderFolder)!);

        var collisions = new List<string>();
        foreach (var shaderFolder in shaderFolders)
        {
            foreach (var file in Directory.EnumerateFiles(shaderFolder, "*.sdsl", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var files = StrideHarness.EffectSystem.FindShaderFiles(name);
                if (files.Count > 1)
                    collisions.Add($"{name}: {string.Join(", ", files)}");
            }
        }
        Assert.That(collisions.Distinct(), Is.Empty);
    }

    static string FindStandardLibsRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "VL.Core")) && Directory.Exists(Path.Combine(dir.FullName, "VL.Stride.Runtime")))
                return dir.FullName;
        throw new InvalidOperationException("The folder of the standard libraries is not above the test output.");
    }
}
