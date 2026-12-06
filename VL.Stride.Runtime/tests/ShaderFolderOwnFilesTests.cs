using NUnit.Framework;
using VL.Stride.Shaders.ShaderFX;
using Stride.Core.Mathematics;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// A node factory reads the shaders of its own folder, also if another visible folder has files of the same names.
/// </summary>
[TestFixture]
public class ShaderFolderOwnFilesTests : StrideTestFixture
{
    const string First = "collisions/own/first";
    const string Second = "collisions/own/second";

    /// <summary>
    /// The shader <c>CollisionOwn_ShaderFX</c> is a ComputeFloat4 with the pin My First in the first folder and a ComputeColor with the pin My Second in the
    /// second. The first folder is visible first, so the effect system finds the file of the first folder for both.
    /// </summary>
    [Test]
    public void NodesOfTwoFoldersWithOneShaderName_EachHasTheOutputAndPinsOfItsOwnFile()
    {
        ShaderFolders.MakeVisible(ShaderFolders.Folder(First));
        ShaderFolders.MakeVisible(ShaderFolders.Folder(Second));

        var first = ShaderFolders.GetNode(ShaderFolders.Folder(First), "CollisionOwn");
        var second = ShaderFolders.GetNode(ShaderFolders.Folder(Second), "CollisionOwn");

        Assert.That(first.Outputs.Single().Type, Is.EqualTo(typeof(SetVar<Vector4>)));
        Assert.That(first.Inputs.Select(i => i.Name), Is.EqualTo(new[] { "My First" }));
        Assert.That(second.Outputs.Single().Type, Is.EqualTo(typeof(SetVar<Color4>)));
        Assert.That(second.Inputs.Select(i => i.Name), Is.EqualTo(new[] { "My Second" }));
    }

    [Test]
    public void FilePathOfTheNode_IsTheFileOfItsOwnFolder()
    {
        ShaderFolders.MakeVisible(ShaderFolders.Folder(First));
        ShaderFolders.MakeVisible(ShaderFolders.Folder(Second));

        var second = ShaderFolders.GetNode(ShaderFolders.Folder(Second), "CollisionOwn");

        Assert.That(second.FilePath, Is.EqualTo(Path.Combine(ShaderFolders.Folder(Second), "shaders", "CollisionOwn_ShaderFX.sdsl")).IgnoreCase);
    }
}
