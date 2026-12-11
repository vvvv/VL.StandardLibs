using NUnit.Framework;
using System.Reflection;
using System.Runtime.CompilerServices;
using VL.Stride.Games;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The <see cref="UnsafeAccessorAttribute"/> methods of VL.Stride.Runtime bind to the internals of the Stride they run with. An accessor is only bound
/// when it is compiled, so a member Stride renamed or whose signature changed doesn't fail the build: it throws MissingMethodException or
/// MissingFieldException when a patch first calls it.
/// </summary>
[TestFixture]
public class UnsafeAccessorTests
{
    static IEnumerable<TestCaseData> Accessors() => typeof(VLGame).Assembly.GetTypes()
        .SelectMany(t => t.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        .Where(m => m.IsDefined(typeof(UnsafeAccessorAttribute)))
        .Select(m => new TestCaseData(m).SetName($"{m.DeclaringType!.Name}.{m.Name}"));

    [Test]
    public void TheAssemblyHasAccessors() => Assert.That(Accessors(), Is.Not.Empty);

    [TestCaseSource(nameof(Accessors))]
    public void BindsToStride(MethodInfo accessor)
    {
        // Compiling the method binds the accessor to its target
        Assert.DoesNotThrow(() => RuntimeHelpers.PrepareMethod(accessor.MethodHandle));
    }
}
