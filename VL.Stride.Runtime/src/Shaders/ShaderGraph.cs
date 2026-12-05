using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using VL.Core;
using VL.Stride.Effects.ComputeFX;
using VL.Stride.Effects.ShaderFX;
using VL.Stride.Effects.TextureFX;
using VL.Stride.Rendering;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Images;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Shaders;
using Stride.Shaders.Compiler;
using Buffer = Stride.Graphics.Buffer;
using static VL.Stride.Shaders.ShaderFX.ShaderFXUtils;
using System.Reactive.Disposables;
using VL.Stride.Rendering.ComputeEffect;
using VL.Stride.Effects;

namespace VL.Stride.Shaders.ShaderFX
{
    public static class ShaderGraph
    {
        /// <summary>
        /// Gives access to the <see cref="CompositeDisposable"/> whose lifetime is tied to the graph being built.
        /// See https://github.com/vvvv/VL.Stride/pull/451 for details.
        /// </summary>
        internal static readonly PropertyKey<CompositeDisposable> GraphSubscriptions = new PropertyKey<CompositeDisposable>(nameof(GraphSubscriptions), typeof(ShaderGraph));

        public static IComputeVoid SomeComputeFXGraph(Buffer buffer)
        {
            var bufferDecl = new DeclBuffer();
            bufferDecl.Resource = buffer;
            var getItem = new GetItemBuffer<float>(bufferDecl, new ComputeValue<uint>());

            var value1 = new ComputeValue<float>();
            var value2 = new ComputeValue<float>();
            var value3 = new ComputeValue<float>();

            var var1 = DeclAndSetVar(getItem);

            var var2 = DeclAndSetVar(value2);

            var var3 = DeclAndSetVar(value3);

            var first = BuildPlus(var1, var2);
            var second = BuildPlus(first, var1);
            var third = BuildPlus(second, var3);

            var finalOrder = BuildFinalShaderGraph(third);

            return finalOrder;
        }

        public static IComputeVoid BuildFinalShaderGraph(IComputeNode root, IEnumerable<IComputeNode> excludes = null)
        {
            if (root is null)
                return new ComputeOrder();

            var tree = root is IComputeVoid ? new[] { root } : root.GetChildren();

            var visited = excludes != null ? new HashSet<IComputeNode>(excludes) : new HashSet<IComputeNode>();
            var flat = tree.TraversePostOrder(n => n.GetChildren(), visited).ToList();

            var statements = flat.OfType<IComputeVoid>();

            var finalOrder = new ComputeOrder(statements);
            return finalOrder;
        }

        public static SetVar<float> BuildPlus(SetVar<float> var1, SetVar<float> var2)
        {
            var getter1 = ShaderFXUtils.GetVarValue(var1);
            var getter2 = ShaderFXUtils.GetVarValue(var2);

            var plus = new BinaryOperation<float>("Plus", getter1, getter2);

            return DeclAndSetVar("PlusResult", plus);
        }

        public static IEnumerable<T> TraversePostOrder<T>(this IEnumerable<T> e, Func<T, IEnumerable<T>> f, HashSet<T> visited) where T : IComputeNode
        {
            foreach (var item in e)
            {
                if (!visited.Contains(item))
                {
                    visited.Add(item);

                    var children = f(item).TraversePostOrder(f, visited);

                    foreach (var child in children)
                        yield return child;

                    yield return item;
                }
            }
        }

        public static IEnumerable<T> Flatten<T>(this IEnumerable<T> e, Func<T, IEnumerable<T>> f)
        {
            return e.SelectMany(c => f(c).Flatten(f)).Concat(e);
        }

        public static IEnumerable<T> ExpandPreOrder<T>(this IEnumerable<T> source, Func<T, IEnumerable<T>> elementSelector)
        {
            var stack = new Stack<IEnumerator<T>>();
            var e = source.GetEnumerator();
            try
            {
                while (true)
                {
                    while (e.MoveNext())
                    {
                        var item = e.Current;
                        yield return item;
                        var elements = elementSelector(item);
                        if (elements == null) continue;
                        stack.Push(e);
                        e = elements.GetEnumerator();
                    }
                    if (stack.Count == 0) break;
                    e.Dispose();
                    e = stack.Pop();
                }
            }
            finally
            {
                e.Dispose();
                while (stack.Count != 0) stack.Pop().Dispose();
            }
        }

        public static VLComputeEffectShader ComposeComputeShader(GraphicsDevice graphicsDevice, IServiceRegistry services, IComputeVoid root)
        {
            var computeEffect = new VLComputeEffectShader(RenderContext.GetShared(services), "ComputeFXGraph");

            if (root != null)
            {
                var context = NewShaderGeneratorContext(graphicsDevice, computeEffect.Parameters, computeEffect.Subscriptions);

                var key = new MaterialComputeColorKeys(MaterialKeys.DiffuseMap, MaterialKeys.DiffuseValue, Color.White);
                var shaderSource = root.GenerateShaderSource(context, key);

                var mixin = new ShaderClassSource("ComputeFXGraph").CreateMixin();
                mixin.AddComposition("Root", shaderSource);

                computeEffect.Parameters.Set(EffectNodeBaseKeys.EffectNodeBaseShader, mixin);
                context.ResolveCompositionPaths(mixin);
            }

            return computeEffect;
        }

        public static TextureFXEffect ComposeShader(GraphicsDevice graphicsDevice, IComputeValue<Vector4> root)
        {
            var effectImageShader = new TextureFXEffect("TextureFXGraphEffect");

            if (root != null)
            {
                var context = NewShaderGeneratorContext(graphicsDevice, effectImageShader.Parameters, effectImageShader.Subscriptions);

                var key = new MaterialComputeColorKeys(MaterialKeys.DiffuseMap, MaterialKeys.DiffuseValue, Color.White);
                var shaderSource = root.GenerateShaderSource(context, key);

                var mixin = new ShaderMixinSource();
                mixin.AddComposition("Root", shaderSource);

                effectImageShader.Parameters.Set(TextureFXGraphKeys.TextureFXRoot, mixin);
                context.ResolveCompositionPaths(mixin);
            }
            return effectImageShader;
        }

        public static DynamicEffectInstance ComposeDrawShader(GraphicsDevice graphicsDevice, IComputeValue<Vector4> vertexRoot, IComputeValue<Color4> pixelRoot)
        {
            var effectImageShader = new DynamicDrawEffectInstance("ShaderFXGraphEffect");

            if (vertexRoot != null && pixelRoot != null)
            {
                var context = NewShaderGeneratorContext(graphicsDevice, effectImageShader.Parameters, effectImageShader.Subscriptions);

                var key = new MaterialComputeColorKeys(MaterialKeys.DiffuseMap, MaterialKeys.DiffuseValue, Color.White);
                var vertexShaderSource = vertexRoot.GenerateShaderSource(context, key);
                var pixelShaderSource = pixelRoot.GenerateShaderSource(context, key);

                var mixin = new ShaderMixinSource();
                mixin.AddComposition("VertexRoot", vertexShaderSource);
                mixin.AddComposition("PixelRoot", pixelShaderSource);

                effectImageShader.Parameters.Set(ShaderFXGraphKeys.ShaderFXRoot, mixin);
                context.ResolveCompositionPaths(mixin);
            }
            return effectImageShader;
        }

        class DynamicDrawEffectInstance : DynamicEffectInstance
        {
            internal readonly CompositeDisposable Subscriptions = new CompositeDisposable();

            public DynamicDrawEffectInstance(string effectName, ParameterCollection parameters = null) : base(effectName, parameters)
            {
            }

            protected override void Destroy()
            {
                Subscriptions.Dispose();
                base.Destroy();
            }
        }

        public static ShaderSource ComposeShaderSource(GraphicsDevice graphicsDevice, IComputeNode root, CompositeDisposable subscriptions)
        {
            if (root != null)
            {
                try
                {
                    var context = NewShaderGeneratorContext(graphicsDevice, new ParameterCollection(), subscriptions);

                    var key = new MaterialComputeColorKeys(MaterialKeys.DiffuseMap, MaterialKeys.DiffuseValue, Color.White);
                    return root.GenerateShaderSource(context, key);
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        internal static ShaderGeneratorContext NewShaderGeneratorContext(GraphicsDevice graphicsDevice, ParameterCollection parameters, CompositeDisposable subscriptions)
        {
            var context = new ShaderGeneratorContext(graphicsDevice)
            {
                Parameters = parameters
            };
            InitializeGraphContext(context, subscriptions);
            return context;
        }

        /// <summary>
        /// Makes the context one nodes can generate in as part of a graph: they can tie the lifetime of what they set up to <paramref name="subscriptions"/>
        /// and register themselves with <see cref="RegisterNode"/>.
        /// Every context a graph is generated with must be set up here.
        /// </summary>
        internal static void InitializeGraphContext(ShaderGeneratorContext context, CompositeDisposable subscriptions)
        {
            context.Tags.Set(GraphSubscriptions, subscriptions);
            context.Tags.Set(NodeRegistryKey, new NodeRegistry());
        }

        /// <summary>
        /// The ShaderFX nodes which generated a source in the graph of a context, one entry per generated source, with the parameter collection and
        /// color space the source was generated for. It lives in the generator context of the graph, which can be used for several parameter
        /// collections (one per pass of a material).
        /// </summary>
        internal sealed class NodeRegistry
        {
            /// <param name="Node">The context of the node which generated the source, null if it has none.</param>
            /// <param name="Pins">The pins whose keys get the composition path of the source appended, subscribed by <see cref="ResolveCompositionPaths"/>.</param>
            /// <param name="VariablesOutsideMaterialGroup">The variables with a pin which the renderer of materials doesn't upload.</param>
            internal sealed record Entry(NodeContext Node, IReadOnlyList<ParameterPin> Pins, IReadOnlyList<string> VariablesOutsideMaterialGroup, ParameterCollection Parameters, ColorSpace ColorSpace);

            // Sources are compared by value (class name), but every node generates a source of its own
            readonly Dictionary<ShaderSource, Entry> entries = new(ReferenceEqualityComparer.Instance);

            public void Add(ShaderSource source, Entry entry) => entries[source] = entry;

            public IReadOnlyCollection<Entry> Entries => entries.Values;

            public bool TryGet(ShaderSource source, out Entry entry) => entries.TryGetValue(source, out entry);
        }

        internal static readonly PropertyKey<NodeRegistry> NodeRegistryKey = new PropertyKey<NodeRegistry>(nameof(NodeRegistry), typeof(ShaderGraph));

        /// <summary>
        /// Called by a ShaderFX node while generating its <paramref name="source"/>. The <paramref name="pinsWithCompositionPath"/> are subscribed to the
        /// collection of the context once the tree the source ends up in is known, see <see cref="ResolveCompositionPaths"/>. They stay without
        /// subscription if the context doesn't belong to a graph which keeps a registry.
        /// </summary>
        internal static void RegisterNode(this ShaderGeneratorContext context, ShaderSource source, NodeContext node,
            IReadOnlyList<ParameterPin> pinsWithCompositionPath, IReadOnlyList<string> variablesOutsideMaterialGroup)
        {
            if (context.Tags.TryGetValue(NodeRegistryKey, out var registry))
                registry.Add(source, new NodeRegistry.Entry(node, pinsWithCompositionPath, variablesOutsideMaterialGroup, context.Parameters, context.ColorSpace));
        }

        /// <summary>
        /// The nodes which registered with <see cref="RegisterNode"/>. If there are none there is nothing to resolve and the tree of the effect
        /// doesn't have to be generated.
        /// </summary>
        internal static IReadOnlyCollection<NodeRegistry.Entry> GetRegisteredNodes(this ShaderGeneratorContext context)
        {
            return context.Tags.TryGetValue(NodeRegistryKey, out var registry) ? registry.Entries : [];
        }

        /// <summary>
        /// Walks the <paramref name="root"/> of an effect's tree and subscribes the pins registered with <see cref="RegisterNode"/> for every
        /// place their source has in it, with the key of that place, to the parameter collection the source was generated for. The path is built like Stride's
        /// mixer does it (see StrideShaderMixer.LinkVariables): a composition <c>name</c> of a parent with the path <c>c</c> gives the child the path
        /// <c>.name + c</c>, element <c>i</c> of an array composition <c>.name[i] + c</c>.
        /// Sources which are not in the tree stay without subscription.
        /// </summary>
        /// <param name="context">The context the graph was generated with, see <see cref="InitializeGraphContext"/>.</param>
        /// <param name="root">The tree of the effect, or the part of it the graph is the root of.</param>
        internal static void ResolveCompositionPaths(this ShaderGeneratorContext context, ShaderSource root)
        {
            if (context.Tags.TryGetValue(NodeRegistryKey, out var registry) && context.TryGetSubscriptions(out var subscriptions))
                ResolveCompositionPaths(registry, subscriptions, root, "");
        }

        static void ResolveCompositionPaths(NodeRegistry registry, CompositeDisposable subscriptions, ShaderSource source, string path)
        {
            if (registry.TryGet(source, out var entry))
            {
                foreach (var pin in entry.Pins)
                    subscriptions.Add(pin.SubscribeTo(entry.Parameters, entry.ColorSpace, path));
            }

            if (source is ShaderMixinSource mixin)
            {
                // The mixins of a mixin source share its path
                foreach (var m in mixin.Mixins)
                    ResolveCompositionPaths(registry, subscriptions, m, path);

                foreach (var (name, composition) in mixin.Compositions)
                {
                    if (composition is ShaderArraySource array)
                    {
                        for (int i = 0; i < array.Values.Count; i++)
                            ResolveCompositionPaths(registry, subscriptions, array.Values[i], $".{name}[{i}]{path}");
                    }
                    else
                    {
                        ResolveCompositionPaths(registry, subscriptions, composition, $".{name}{path}");
                    }
                }
            }
        }

        /// <summary>
        /// The mixin tree of an effect for the permutation parameters of the collection, generated like the effect system does before it compiles.
        /// It contains the shader sources of the collection by reference, at the place where Stride's mixer links their variables.
        /// </summary>
        internal static ShaderMixinSource GenerateEffectMixin(string effectName, ParameterCollection parameters)
        {
            var compilerParameters = new CompilerParameters();
            foreach (var info in parameters.ParameterKeyInfos)
            {
                if (info.Key.Type == ParameterKeyType.Permutation)
                    compilerParameters.SetObject(info.Key, parameters.GetObject(info.Key));
            }
            return ShaderMixinManager.Generate(effectName, compilerParameters);
        }

        public static bool TryGetSubscriptions(this ShaderGeneratorContext context, out CompositeDisposable subscriptions)
        {
            return context.Tags.TryGetValue(GraphSubscriptions, out subscriptions);
        }
    }
}
