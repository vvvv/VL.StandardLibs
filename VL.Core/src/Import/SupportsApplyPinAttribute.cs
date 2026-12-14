using System;

namespace VL.Core.Import;

/// <summary>
/// Lets an operation with several outputs have an Apply pin.
/// <para>
/// With the Apply pin, a node can be switched off: while Apply is false the operation doesn't run.
/// The pin comes with every operation that has a single output (or none) and whose first input can be assigned to that output.
/// An operation with several outputs has to ask for it with this attribute, because what the other outputs should be is up to the operation.
/// </para>
/// <para>
/// While Apply is false the first output passes the first input through, so the first input must be assignable to the type of the first output.
/// All other outputs have the default of their type (<c>false</c>, <c>0</c>, <c>null</c>, ...).
/// </para>
/// </summary>
/// <example>
/// <code>
/// [SupportsApplyPin]
/// public static float Scale(float input, out bool changed)
/// </code>
/// While Apply is false, the output is <c>input</c> and <c>changed</c> is <c>false</c>.
/// </example>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class SupportsApplyPinAttribute : Attribute
{
}
