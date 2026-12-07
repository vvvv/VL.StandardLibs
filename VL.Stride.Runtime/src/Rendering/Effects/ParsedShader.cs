using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Shaders;
using Stride.Shaders.Core;
using Stride.Shaders.Core.Analysis;
using Stride.Shaders.Parsing;
using Stride.Shaders.Parsing.SDSL.AST;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using VL.Stride.Shaders.ShaderFX;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Stride.Rendering
{
    public class ParsedShader
    {
        public readonly ShaderFile Shader;
        public readonly ShaderClass ShaderClass;

        // base shaders
        public IReadOnlyList<ParsedShader> BaseShaders => baseShaders;
        private readonly List<ParsedShader> baseShaders = new List<ParsedShader>();

        // compositions
        public IReadOnlyDictionary<string, CompositionInput> Compositions => compositions;
        private readonly Dictionary<string, CompositionInput> compositions;

        public IReadOnlyDictionary<string, CompositionInput> CompositionsWithBaseShaders => compositionsWithBaseShaders.Value;

        Lazy<IReadOnlyDictionary<string, CompositionInput>> compositionsWithBaseShaders;

        /// <summary>
        /// The variables and samplers the shader declares, in the order of the file, the members of its cbuffer and rgroup blocks included, without the streams.
        /// A sampler declared outside of a block is a <see cref="ShaderSamplerState"/>, all others are a <see cref="ShaderMember"/>.
        /// </summary>
        public readonly IReadOnlyList<MethodOrMember> Declarations;
        public readonly IReadOnlyDictionary<string, MethodOrMember> DeclarationsByName;

        /// <summary>The <see cref="Declarations"/> which are a <see cref="ShaderMember"/>.</summary>
        public readonly IReadOnlyList<ShaderMember> Variables;
        public readonly IReadOnlyDictionary<string, ShaderMember> VariablesByName;

        private readonly Dictionary<ShaderMember, ShaderBuffer> bufferOfVariable;

        public string FilePath { get; }

        private IEnumerable<CompositionInput> GetCompositionsWithBaseShaders()
        {
            foreach (var comp in Compositions)
            {
                yield return comp.Value;
            }

            foreach (var baseClass in BaseShaders)
            {
                foreach (var baseComp in baseClass.Compositions)
                {
                    yield return baseComp.Value;
                }
            }
        }

        public ParsedShader(ShaderFile shader, string filePath)
        {
            Shader = shader;
            FilePath = filePath;
            ShaderClass = Shader.RootDeclarations.FirstOrDefault() as ShaderClass ?? Shader.Namespaces.FirstOrDefault()?.Declarations.FirstOrDefault() as ShaderClass; ;
            var buffers = ShaderClass?.Elements.OfType<ShaderBuffer>() ?? [];
            bufferOfVariable = buffers.SelectMany(b => b.Members, (b, v) => (b, v)).ToDictionary(x => x.v, x => x.b);
            Declarations = (ShaderClass?.Elements ?? [])
                .SelectMany(IEnumerable<MethodOrMember> (e) => e switch
                {
                    ShaderMember v => [v],
                    ShaderSamplerState s => [s],
                    ShaderBuffer b => b.Members,
                    _ => []
                })
                .Where(d => d is not ShaderMember { StreamKind: not StreamKind.None })
                .ToList(); //should include parent shaders?
            DeclarationsByName = Declarations.ToDictionary(GetName);
            Variables = Declarations.OfType<ShaderMember>().ToList();
            VariablesByName = Variables.ToDictionary(v => v.Name.ToString());
            compositions = Variables
                .Select((v, i) => (v, i))
                .Where(v => v.v.IsCompose)
                .Select(v => new CompositionInput(v.v, v.i))
                .ToDictionary(v => v.Name);

            compositionsWithBaseShaders = new Lazy<IReadOnlyDictionary<string, CompositionInput>>(() => GetCompositionsWithBaseShaders().ToDictionary(c => c.Name));
        }

        /// <summary>The cbuffer or rgroup block the declaration is in, null if it is outside of one.</summary>
        public ShaderBuffer GetBuffer(MethodOrMember declaration) => declaration is ShaderMember variable ? bufferOfVariable.GetValueOrDefault(variable) : null;

        /// <summary>The name of the parameter key of the declaration: <c>Shader.Name</c>.</summary>
        public string GetKeyName(MethodOrMember declaration) => ShaderClass.Name + "." + GetName(declaration);

        static string GetName(MethodOrMember declaration) => declaration switch
        {
            ShaderMember v => v.Name,
            ShaderSamplerState s => s.Name,
            _ => throw new ArgumentException($"Not a variable or sampler: {declaration}", nameof(declaration))
        };

        public void AddBaseShader(ParsedShader baseShader)
        {
            if (!baseShaders.Contains(baseShader))
                baseShaders.Add(baseShader);

        }

        public IEnumerable<ParameterKey> GetUniformInputs()
        {
            foreach (var d in Declarations)
            {
                var keyName = GetKeyName(d);
                var key = d is ShaderMember v ? GetUniformInput(v, keyName) : new ObjectParameterKey<SamplerState>(keyName);
                if (key != null)
                    yield return key;
            }
        }

        static ParameterKey GetUniformInput(ShaderMember v, string keyName)
        {
            // The parser only knows the type as written, the type symbol (ShaderMember.Type) is resolved while compiling
            switch (v.TypeName.ToSymbol())
            {
                case ScalarType s when s.Type == Scalar.Float:
                    return ParameterKeys.NewValue(v.Value.GetFloatValue(), keyName);
                case ScalarType s when s.Type == Scalar.Int:
                    return ParameterKeys.NewValue(v.Value.GetIntValue(), keyName);
                case ScalarType s when s.Type == Scalar.UInt:
                    return ParameterKeys.NewValue(v.Value.GetUIntValue(), keyName);
                case ScalarType s when s.Type == Scalar.Boolean:
                    return ParameterKeys.NewValue(v.Value.GetBoolDefault(), keyName);
                case VectorType vt when vt.BaseType.Type == Scalar.Float && vt.Size == 2:
                    return ParameterKeys.NewValue(v.Value.GetVector2(), keyName);
                case VectorType vt when vt.BaseType.Type == Scalar.Float && vt.Size == 3:
                    return ParameterKeys.NewValue(v.Value.GetVector3(), keyName);
                case VectorType vt when vt.BaseType.Type == Scalar.Float && vt.Size == 4 && v.TryGetAttribute(ShaderMetadata.ColorAttributeName, out _):
                    return ParameterKeys.NewValue(new Color4(v.Value.GetVector4()), keyName);
                case VectorType vt when vt.BaseType.Type == Scalar.Float && vt.Size == 4:
                    return ParameterKeys.NewValue(v.Value.GetVector4(), keyName);
                case MatrixType m when m.BaseType.Type == Scalar.Float && m.Rows == 4 && m.Columns == 4:
                    return ParameterKeys.NewValue(Matrix.Identity, keyName);
                case VectorType vt when vt.BaseType.Type == Scalar.Int && vt.Size == 2:
                    return ParameterKeys.NewValue(v.Value.GetInt2(), keyName);
                case VectorType vt when vt.BaseType.Type == Scalar.Int && vt.Size == 3:
                    return ParameterKeys.NewValue(v.Value.GetInt3(), keyName);
                case VectorType vt when vt.BaseType.Type == Scalar.Int && vt.Size == 4:
                    return ParameterKeys.NewValue(v.Value.GetInt4(), keyName);
            }

            var typeName = v.TypeName.Name;
            if (typeName.Contains("Texture"))
                return new ObjectParameterKey<Texture>(keyName);
            if (typeName is "SamplerState" or "SamplerComparisonState")
                return new ObjectParameterKey<SamplerState>(keyName);
            if (typeName.Contains("Buffer"))
                return new ObjectParameterKey<Buffer>(keyName);
            return null;
        }

        public override string ToString()
        {
            return ShaderClass?.ToString() ?? base.ToString();
        }
    }

    public class ParsedShaderRef
    {
        public ParsedShader ParsedShader;
        public Stack<ParsedShader> ParentShaders = new Stack<ParsedShader>();
    }

    public class UniformInput
    {
        public string Name;
        public Type Type;

    }

    public class CompositionInput
    {
        public readonly string Name;
        public readonly string TypeName;
        public readonly string Summary;
        public readonly string Remarks;
        public readonly bool IsOptional;
        public readonly PermutationParameterKey<ShaderSource> Key;

        /// <summary>
        /// The local index of this variable in the shader file.
        /// </summary>
        public readonly int LocalIndex;

        public readonly ShaderMember Variable;

        public CompositionInput(ShaderMember v, int localIndex)
        {
            Name = v.Name.ToString();

            // parse attributes
            foreach (var attr in v.Attributes?.OfType<AnyShaderAttribute>() ?? Enumerable.Empty<AnyShaderAttribute>())
            {
                switch (attr.Name)
                {
                    case ShaderMetadata.OptionalName:
                        IsOptional = true;
                        break;
                    case ShaderMetadata.SummaryName:
                        Summary = (attr.Parameters.ElementAtOrDefault(0) as StringLiteral)?.Value;
                        break;
                    case ShaderMetadata.RemarksName:
                        Remarks = (attr.Parameters.ElementAtOrDefault(0) as StringLiteral)?.Value;
                        break;
                    default:
                        break;
                }
            }

            TypeName = v.TypeName;

            Key = new PermutationParameterKey<ShaderSource>(Name);
            LocalIndex = localIndex;
            Variable = v;
        }

        // cache
        ShaderSource defaultShaderSource;
        IComputeNode defaultComputeNode;
        IComputeNode defaultGetter;

        public IComputeNode GetDefaultComputeNode(bool forPatch = false)
        {
            if (defaultComputeNode != null)
                return forPatch ? defaultComputeNode : defaultGetter ?? defaultComputeNode;

            try
            {
                if (knownShaderFXTypeInputs.TryGetValue(TypeName, out var compDefault))
                {
                    var def = compDefault.Factory(CompilationDefaultValue);
                    defaultComputeNode = def.func;
                    defaultGetter = def.getter;
                    return forPatch ? defaultComputeNode : defaultGetter ?? defaultComputeNode;
                }

                defaultComputeNode = new ShaderSourceComputeNode(new ShaderClassSource(TypeName));
                return defaultComputeNode;
            }
            catch
            {
                return null;
            }
        }

        public object CompilationDefaultValue
        {
            get
            {
                if (cachedCompilationDefaultValue != null)
                    return cachedCompilationDefaultValue;

                if (!knownShaderFXTypeInputs.TryGetValue(TypeName, out var typeDefault))
                    return null;

                if (!Variable.TryGetAttribute(ShaderMetadata.DefaultName, out var attribute))
                    return cachedCompilationDefaultValue = typeDefault.BoxedDefault;

                return cachedCompilationDefaultValue = attribute.ParseBoxed(typeDefault.ValueType);
            }
        }
        object cachedCompilationDefaultValue;

        public ShaderSource GetDefaultShaderSource(ShaderGeneratorContext context, MaterialComputeColorKeys baseKeys)
        {
            if (defaultShaderSource != null)
                return defaultShaderSource;

            var defaultNode = GetDefaultComputeNode();

            if (defaultNode != null)
            {
                defaultShaderSource = defaultNode.GenerateShaderSource(context, baseKeys);
                return defaultShaderSource;
            }
            else
            {
                defaultShaderSource = new ShaderClassSource(TypeName);
                return defaultShaderSource;
            }
        }

        static Dictionary<string, CompDefault> knownShaderFXTypeInputs = new Dictionary<string, CompDefault>()
        {
            { "ComputeVoid", new CompDefaultVoid() },
            { "ComputeFloat", new CompDefaultValue<float>() },
            { "ComputeFloat2", new CompDefaultValue<Vector2>() },
            { "ComputeFloat3", new CompDefaultValue<Vector3>() },
            { "ComputeFloat4", new CompDefaultValue<Vector4>() },
            { "ComputeColor", new CompDefaultValue<Color4>() },
            { "ComputeMatrix", new CompDefaultValue<Matrix>() },
            { "ComputeBool", new CompDefaultValue<bool>() },
            { "ComputeInt", new CompDefaultValue<int>() },
            { "ComputeInt2", new CompDefaultValue<Int2>() },
            { "ComputeInt3", new CompDefaultValue<Int3>() },
            { "ComputeInt4", new CompDefaultValue<Int4>() },
            { "ComputeUInt", new CompDefaultValue<uint>() },
        };

        abstract class CompDefault
        {
            public readonly object BoxedDefault;
            public readonly Func<object, (IComputeNode func, IComputeNode getter)> Factory;
            public readonly Type ValueType;

            public CompDefault(object defaultValue, Func<object, (IComputeNode func, IComputeNode getter)> factory, Type valueType)
            {
                BoxedDefault = defaultValue;
                Factory = factory;
                ValueType = valueType;
            }
        }

        class CompDefaultVoid : CompDefault
        {
            public CompDefaultVoid()
                : base(null, _ => (new ComputeOrder(), null), null)
            {
            }
        }

        class CompDefaultValue<T> : CompDefault where T : struct
        {
            public CompDefaultValue(T defaultValue = default)
                : base(defaultValue, BuildInput, typeof(T))
            {
            }

            static (IComputeNode, IComputeNode) BuildInput(object boxedDefaultValue)
            {
                var input = new InputValue<T>();
                 if (boxedDefaultValue is T defaultValue)
                    input.Input = defaultValue;
                return (ShaderFXUtils.DeclAndSetVar("Default", input), input);
            }
        }

        class ShaderSourceComputeNode : IComputeNode
        {
            readonly ShaderSource shaderSource;

            public ShaderSourceComputeNode(ShaderSource shader)
                => shaderSource = shader;

            public ShaderSource GenerateShaderSource(ShaderGeneratorContext context, MaterialComputeColorKeys baseKeys)
            {
                return shaderSource;
            }

            public IEnumerable<IComputeNode> GetChildren(object context = null)
            {
                return Enumerable.Empty<IComputeNode>();
            }
        }
    }
}
