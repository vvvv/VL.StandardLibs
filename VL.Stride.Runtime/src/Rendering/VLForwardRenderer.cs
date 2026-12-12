// Copyright (c) Stride contributors (https://stride3d.net) and Silicon Studio Corp. (https://www.siliconstudio.co.jp)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Stride.Core;
using Stride.Core.Annotations;
using Stride.Core.Collections;
using Stride.Core.Diagnostics;
using Stride.Core.Mathematics;
using Stride.Core.Storage;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Compositing;
using Stride.Rendering.Images;
using Stride.Rendering.Lights;
using Stride.Rendering.Shadows;
using Stride.Rendering.SubsurfaceScattering;
using Stride.VirtualReality;
using VL.Lib.Mathematics;

namespace VL.Stride.Rendering
{
    /// <summary>
    /// Same as the Stride ForwardRenderer class, but with additional ViewportSettings that work similar to the VRSettings.
    /// Renders your game. It should use current <see cref="RenderContext.RenderView"/> and <see cref="CameraComponentRendererExtensions.GetCurrentCamera"/>.
    /// </summary>
    [Display("VL Forward Renderer")]
    public partial class VLForwardRenderer : SceneRendererBase, ISharedRenderer
    {
        private static readonly ProfilingKey CollectCoreKey = new ProfilingKey("VLForwardRenderer.CollectCore");
        private static readonly ProfilingKey DrawCoreKey = new ProfilingKey("VLForwardRenderer.DrawCore");

        public VLForwardRenderer()
        {

        }

        // TODO: should we use GraphicsDeviceManager.PreferredBackBufferFormat?
        public const PixelFormat DepthBufferFormat = PixelFormat.D24_UNorm_S8_UInt;

        private IShadowMapRenderer shadowMapRenderer;
        private Texture depthStencilROCached;
        private readonly HashSet<(MultisampleCount Requested, PixelFormat DepthFormat)> loggedFallbacks = [];

        // The multisample count and depth format of the view being drawn, taken from the output its stages were collected with
        private MultisampleCount drawMultisampleCount = MultisampleCount.None;
        private PixelFormat drawDepthStencilFormat = DepthBufferFormat;
        private VRDeviceSystem vrSystem;

        // True when viewDepthStencil holds the resolved depth of the multisampled depth buffer, for the current view
        private bool msaaDepthResolved;

        // True while nothing has written the multisampled depth buffer since it was resolved into viewDepthStencil
        private bool msaaResolvedDepthIsCurrent;

        private readonly Logger logger = GlobalLogger.GetLogger(nameof(ForwardRenderer));

        private readonly List<Texture> currentRenderTargets = new List<Texture>();
        private readonly List<Texture> currentRenderTargetsNonMSAA = new List<Texture>();
        private Texture currentDepthStencil;
        private Texture currentDepthStencilNonMSAA;

        protected Texture viewOutputTarget;
        protected Texture viewDepthStencil;

        protected int ViewCount { get; private set; }

        protected int ViewIndex { get; private set; }

        private ViewportState currentViewportState = new ViewportState();

        public ClearRenderer Clear { get; set; } = new ClearRenderer();

        /// <summary>
        /// Enable Light Probe.
        /// </summary>
        public bool LightProbes { get; set; } = false;

        /// <summary>
        /// The main render stage for opaque geometry.
        /// </summary>
        public RenderStage OpaqueRenderStage { get; set; }

        /// <summary>
        /// The transparent render stage for transparent geometry.
        /// </summary>
        public RenderStage TransparentRenderStage { get; set; }

        /// <summary>
        /// The shadow map render stages for shadow casters. No shadow rendering will happen if null.
        /// </summary>
        [MemberCollection(NotNullItems = true)]
        public List<RenderStage> ShadowMapRenderStages { get; } = new List<RenderStage>();

        /// <summary>
        /// The G-Buffer render stage to render depth buffer and possibly some other extra info to buffers (i.e. normals)
        /// </summary>
        public RenderStage GBufferRenderStage { get; set; }

        /// <summary>
        /// The post effects renderer.
        /// </summary>
        public IPostProcessingEffects PostEffects { get; set; }

        /// <summary>
        /// Light shafts effect
        /// </summary>
        public LightShafts LightShafts { get; set; }

        /// <summary>
        /// Virtual Reality related settings
        /// </summary>
        public VRRendererSettings VRSettings { get; set; }

        /// <summary>
        /// Multi viewport related settings
        /// </summary>
        public ViewportSettings ViewportSettings { get; set; } = new ViewportSettings();

        /// <summary>
        /// Separable subsurface scattering effect
        /// </summary>
        public SubsurfaceScatteringBlur SubsurfaceScatteringBlurEffect { get; set; }

        /// <summary>
        /// The level of multi-sampling. A change applies from the next frame.
        /// </summary>
        public MultisampleCount MSAALevel { get; set; } = MultisampleCount.None;

        /// <summary>
        /// MSAA Resolver is used to resolve multi-sampled render targets into normal render targets
        /// </summary>
        [NotNull]
        public MSAAResolver MSAAResolver { get; } = new MSAAResolver();

        /// <summary>
        /// If true, depth buffer generated during <see cref="OpaqueRenderStage"/> will be available as a shader resource named DepthBase.DepthStencil during <see cref="TransparentRenderStage"/>.
        /// </summary>
        /// <remarks>
        /// This is needed by some effects such as particles soft edges.
        /// 
        /// On recent platforms that can bind depth buffer as read-only (<see cref="GraphicsDeviceFeatures.HasDepthAsReadOnlyRT"/>), depth buffer will be used as is. Otherwise, a copy will be generated.
        /// </remarks>
        [DefaultValue(true)]
        public bool BindDepthAsResourceDuringTransparentRendering { get; set; } = true;

        /// <summary>
        /// If true, render target generated during <see cref="OpaqueRenderStage"/> will be available as a shader resource named OpaqueBase.OpaqueRenderTarget during <see cref="TransparentRenderStage"/>.
        /// </summary>
        [DefaultValue(false)]
        public bool BindOpaqueAsResourceDuringTransparentRendering { get; set; }

        protected override void InitializeCore()
        {
            base.InitializeCore();

            shadowMapRenderer = Context.RenderSystem.RenderFeatures.OfType<MeshRenderFeature>().FirstOrDefault()?.RenderFeatures.OfType<ForwardLightingRenderFeature>().FirstOrDefault()?.ShadowMapRenderer;

            var camera = Context.GetCurrentCamera();

            vrSystem = Services.GetService<VRDeviceSystem>();
            var vrSettings = this.VRSettings;
            if (vrSystem != null && vrSettings != null)
            {
                if (vrSettings.Enabled)
                {
                    var requiredDescs = vrSettings.RequiredApis.ToArray();
                    vrSystem.PreferredApis = requiredDescs.Select(x => x.Api).Distinct().ToArray();

                    // remove VR API duplicates and keep first desired config only
                    var preferredScalings = new Dictionary<VRApi, float>();
                    foreach (var desc in requiredDescs)
                    {
                        if (!preferredScalings.ContainsKey(desc.Api))
                            preferredScalings[desc.Api] = desc.ResolutionScale;
                    }
                    vrSystem.PreferredScalings = preferredScalings;

                    vrSystem.RequireMirror = vrSettings.CopyMirror;
                    vrSystem.MirrorWidth = GraphicsDevice.Presenter.BackBuffer.Width;
                    vrSystem.MirrorHeight = GraphicsDevice.Presenter.BackBuffer.Height;
                    vrSystem.RequestPassthrough = vrSettings.RequestPassthrough;

                    vrSystem.Enabled = true; //careful this will trigger the whole chain of initialization!
                    vrSystem.Visible = true;

                    vrSettings.VRDevice = vrSystem.Device;

                    vrSystem.PreviousUseCustomProjectionMatrix = camera.UseCustomProjectionMatrix;
                    vrSystem.PreviousUseCustomViewMatrix = camera.UseCustomViewMatrix;
                    vrSystem.PreviousCameraProjection = camera.ProjectionMatrix;

                    if (vrSettings.VRDevice.SupportsOverlays)
                    {
                        foreach (var overlay in vrSettings.Overlays)
                        {
                            if (overlay != null && overlay.Texture != null)
                            {
                                overlay.Overlay = vrSettings.VRDevice.CreateOverlay(overlay.Texture.Width, overlay.Texture.Height, overlay.Texture.MipLevelCount, (int)overlay.Texture.MultisampleCount);
                            }
                        }
                    }
                }
                else
                {
                    vrSystem.Enabled = false;
                    vrSystem.Visible = false;

                    vrSettings.VRDevice = null;

                    if (vrSystem.Device != null) //we had a device before so we know we need to restore the camera
                    {
                        camera.UseCustomViewMatrix = vrSystem.PreviousUseCustomViewMatrix;
                        camera.UseCustomProjectionMatrix = vrSystem.PreviousUseCustomProjectionMatrix;
                        camera.ProjectionMatrix = vrSystem.PreviousCameraProjection;
                    }
                }
            }
        }

        // Clamps MSAALevel to what the device supports for the depth format of a view.
        private MultisampleCount ClampMultisampleCount(PixelFormat depthFormat)
        {
            if (MSAALevel == MultisampleCount.None)
                return MultisampleCount.None;

            var colorMax = GraphicsDevice.Features[PixelFormat.R16G16B16A16_Float].MultisampleCountMax;
            var depthMax = GraphicsDevice.Features[depthFormat].MultisampleCountMax;

            var count = (MultisampleCount)Math.Min((int)MSAALevel, (int)colorMax);
            count = (MultisampleCount)Math.Min((int)count, (int)depthMax);

            // Direct3D has MSAA support starting from version 11 because it requires multisample depth
            // buffers as shader resource views.
            var hasMultisampleDepthAsSRV = GraphicsDevice.Features.HasMultiSampleDepthAsSRV;
            if (!hasMultisampleDepthAsSRV)
                count = MultisampleCount.None;

            if (count != MSAALevel && loggedFallbacks.Add((MSAALevel, depthFormat)))
            {
                var because =
                    !hasMultisampleDepthAsSRV
                        ? "this device cannot read a multisampled depth buffer as a shader resource"
                    : depthMax < MSAALevel
                        ? $"this device supports at most {(int) depthMax} samples for {depthFormat}"
                        : $"this device supports at most {(int) colorMax} samples for {PixelFormat.R16G16B16A16_Float}";

                logger.Warning($"Multisample count of {(int) MSAALevel} samples not available, because " +
                               $"{because}. Falling back to {(int) count} samples.");
            }

            return count;
        }

        protected virtual void CollectStages(RenderContext context)
        {
            if (OpaqueRenderStage != null)
            {
                OpaqueRenderStage.OutputValidator.BeginCustomValidation(context.RenderOutput.DepthStencilFormat, context.RenderOutput.MultisampleCount);
                ValidateOpaqueStageOutput(OpaqueRenderStage.OutputValidator, context);
                OpaqueRenderStage.OutputValidator.EndCustomValidation();
            }

            if (TransparentRenderStage != null)
            {
                TransparentRenderStage.OutputValidator.Validate(ref context.RenderOutput);
            }

            if (GBufferRenderStage != null && LightProbes)
            {
                GBufferRenderStage.Output = new RenderOutputDescription(PixelFormat.None, context.RenderOutput.DepthStencilFormat, context.RenderOutput.MultisampleCount);
            }
        }

        protected virtual void ValidateOpaqueStageOutput(RenderOutputValidator renderOutputValidator, RenderContext renderContext)
        {
            renderOutputValidator.Add<ColorTargetSemantic>(renderContext.RenderOutput.RenderTargetFormat0);

            if (PostEffects != null)
            {
                if (PostEffects.RequiresNormalBuffer)
                {
                    renderOutputValidator.Add<NormalTargetSemantic>(Platform.Type == PlatformType.Android || Platform.Type == PlatformType.iOS
                        ? PixelFormat.R16G16B16A16_Float
                        : PixelFormat.R10G10B10A2_UNorm);
                }

                if (PostEffects.RequiresSpecularRoughnessBuffer)
                {
                    renderOutputValidator.Add<SpecularColorRoughnessTargetSemantic>(PixelFormat.R8G8B8A8_UNorm);
                }

                if (PostEffects.RequiresVelocityBuffer)
                {
                    renderOutputValidator.Add<VelocityTargetSemantic>(PixelFormat.R16G16_Float);
                }

                if (SubsurfaceScatteringBlurEffect != null)
                {
                    // TODO: This is just a workaround for now, because I can't sample an integer texture in a post process.
                    //       Should use this instead: PixelFormat.R8_UInt
                    renderOutputValidator.Add<MaterialIndexTargetSemantic>(PixelFormat.R16_Float);
                }
            }
        }

        protected virtual void CollectView(RenderContext context)
        {
            // Fill RenderStage formats and register render stages to main view
            if (OpaqueRenderStage != null)
            {
                context.RenderView.RenderStages.Add(OpaqueRenderStage);
            }

            if (TransparentRenderStage != null)
            {
                context.RenderView.RenderStages.Add(TransparentRenderStage);
            }

            if (GBufferRenderStage != null && LightProbes)
            {
                context.RenderView.RenderStages.Add(GBufferRenderStage);
            }
        }

        protected override unsafe void CollectCore(RenderContext context)
        {
            using var _ = Profiler.Begin(CollectCoreKey);

            var camera = context.GetCurrentCamera();

            if (context.RenderView == null)
                throw new NullReferenceException(nameof(context.RenderView) + " is null. Please make sure you have your camera correctly set.");

            // Setup pixel formats for RenderStage
            using (context.SaveRenderOutputAndRestore())
            {
                // Mark this view as requiring shadows
                shadowMapRenderer?.RenderViewsWithShadows.Add(context.RenderView);

                // The pipelines must match the depth buffer that is bound when drawing
                var depthStencilFormat = context.RenderOutput.DepthStencilFormat;
                if (depthStencilFormat == PixelFormat.None)
                    depthStencilFormat = DepthBufferFormat;

                var multisampleCount = ClampMultisampleCount(depthStencilFormat);

                context.RenderOutput = new RenderOutputDescription(PostEffects != null ? PixelFormat.R16G16B16A16_Float : context.RenderOutput.RenderTargetFormat0, depthStencilFormat, multisampleCount);

                CollectStages(context);

                var vrSettings = this.VRSettings;
                if (vrSettings != null && vrSettings.Enabled && vrSettings.VRDevice != null && vrSettings.VRDevice.CanInitialize)
                {
                    Vector3 cameraPos, cameraScale;
                    Matrix cameraRot;

                    if (!vrSystem.PreviousUseCustomViewMatrix)
                    {
                        camera.Entity.Transform.WorldMatrix.Decompose(out cameraScale, out cameraRot, out cameraPos);
                    }
                    else
                    {
                        camera.ViewMatrix.Decompose(out cameraScale, out cameraRot, out cameraPos);
                        cameraRot.Transpose();
                        Vector3.Negate(ref cameraPos, out cameraPos);
                        Vector3.TransformCoordinate(ref cameraPos, ref cameraRot, out cameraPos);
                    }

                    if (vrSettings.IgnoreCameraRotation)
                    {
                        cameraRot = Matrix.Identity;
                    }

                    if (vrSettings.VRDevice is StereoscopicSettings.StereoscopicVRDevice stereoscopicDevice)
                    {
                        var cameraAspectRatio = camera.ActuallyUsedAspectRatio > MathUtil.ZeroTolerance ? camera.ActuallyUsedAspectRatio : camera.AspectRatio;
                        stereoscopicDevice.SetCameraProjectionParameters(camera.VerticalFieldOfView, cameraAspectRatio, camera.ProjectionMatrix.M32);
                    }

                    // Compute both view and projection matrices
                    Matrix* viewMatrices = stackalloc Matrix[2];
                    Matrix* projectionMatrices = stackalloc Matrix[2];
                    for (var i = 0; i < 2; ++i)
                        vrSettings.VRDevice.ReadEyeParameters(i == 0 ? Eyes.Left : Eyes.Right, camera.NearClipPlane, camera.FarClipPlane, ref cameraPos, ref cameraRot, vrSettings.IgnoreDeviceRotation, vrSettings.IgnoreDevicePosition, out viewMatrices[i], out projectionMatrices[i]);

                    // if the VRDevice disagreed with the near and far plane, we must re-discover them and follow:
                    var near = projectionMatrices[0].M43 / projectionMatrices[0].M33;
                    var far = near * (-projectionMatrices[0].M33 / (-projectionMatrices[0].M33 - 1));
                    if (Math.Abs(near - camera.NearClipPlane) > 1e-8f)
                        camera.NearClipPlane = near;
                    if (Math.Abs(near - camera.FarClipPlane) > 1e-8f)
                        camera.FarClipPlane = far;

                    // Compute a view matrix and projection matrix that cover both eyes for shadow map and culling
                    ComputeCommonViewMatrices(context, viewMatrices, projectionMatrices);
                    var commonView = context.RenderView;

                    // Notify lighting system this view only purpose is for shared lighting, it is not being drawn directly.
                    commonView.Flags |= RenderViewFlags.NotDrawn;

                    // Collect now, and use result for both eyes
                    CollectView(context);
                    context.VisibilityGroup.TryCollect(commonView);

                    // StereoscopicSwapChainGraphicsPresenter is the only presenter making use of left/right eye buffer.
                    // In that case each eye renders to its own full-resolution target, so the viewport used for
                    // screen-space/culling computations here must be the full eye size, not half of the merged
                    // side-by-side frame (which only applies to the shared-target VR path).
                    bool isStereoscopic = GraphicsDevice.Presenter.LeftEyeBuffer != null;
                    var eyeViewportWidth = isStereoscopic
                        ? vrSettings.VRDevice.ActualRenderFrameSize.Width
                        : vrSettings.VRDevice.ActualRenderFrameSize.Width / 2.0f;

                    for (var i = 0; i < 2; i++)
                    {
                        using (context.PushRenderViewAndRestore(vrSettings.RenderViews[i]))
                        using (context.SaveViewportAndRestore())
                        {
                            context.RenderSystem.Views.Add(context.RenderView);
                            context.RenderView.LightingView = commonView;
                            context.ViewportState.Viewport0 = new Viewport(0, 0, eyeViewportWidth, vrSettings.VRDevice.ActualRenderFrameSize.Height);

                            //change camera params for eye
                            camera.ViewMatrix = viewMatrices[i];
                            camera.ProjectionMatrix = projectionMatrices[i];
                            camera.UseCustomProjectionMatrix = true;
                            camera.UseCustomViewMatrix = true;
                            camera.Update();

                            //write params to view
                            SceneCameraRenderer.UpdateCameraToRenderView(context, context.RenderView, camera);

                            // Copy culling results
                            context.VisibilityGroup.Copy(commonView, context.RenderView);

                            CollectView(context);

                            LightShafts?.Collect(context);

                            PostEffects?.Collect(context);
                        }
                    }

                    if (vrSettings.VRDevice.SupportsOverlays)
                    {
                        foreach (var overlay in vrSettings.Overlays)
                        {
                            if (overlay != null && overlay.Texture != null)
                            {
                                overlay.Overlay.Position = overlay.LocalPosition;
                                overlay.Overlay.Rotation = overlay.LocalRotation;
                                overlay.Overlay.SurfaceSize = overlay.SurfaceSize;
                                overlay.Overlay.FollowHeadRotation = overlay.FollowsHeadRotation;
                            }
                        }
                    }
                }
                else if (ViewportSettings.Enabled && ViewportSettings.Views?.Count > 0)
                {
                    if (ViewportSettings.ViewportRenderInfo != null)
                        ViewportSettings.ViewportRenderInfo.CameraComponent = camera;

                    var cullingMask = context.RenderView.CullingMask;
                    var stages = context.RenderView.RenderStages;
                    shadowMapRenderer?.RenderViewsWithShadows.Remove(context.RenderView);
                    var prevViewMatrix = camera.ViewMatrix;
                    var prevProjMatrix = camera.ProjectionMatrix;

                    for (var i = 0; i < ViewportSettings.Views.Count; i++)
                    {
                        var currentView = ViewportSettings.Views[i];
                        currentView.View.CullingMask = cullingMask;

                        for (int j = 0; j < stages.Count; j++)
                        {
                            currentView.View.RenderStages.Add(stages[j]);
                        }

                        using (context.PushRenderViewAndRestore(currentView.View))
                        using (context.SaveViewportAndRestore())
                        {
                            shadowMapRenderer?.RenderViewsWithShadows.Add(context.RenderView);
                            context.RenderSystem.Views.Add(context.RenderView);
                            context.RenderView.LightingView = context.RenderView;
                            context.ViewportState = currentViewportState;
                            context.ViewportState.Viewport0 = Unsafe.As<ViewportF, Viewport>(ref currentView.Viewport);

                            //change camera params for eye
                            camera.ViewMatrix = currentView.View.View;
                            camera.ProjectionMatrix = currentView.View.Projection;
                            camera.UseCustomProjectionMatrix = true;
                            camera.UseCustomViewMatrix = true;

                            //write params to view
                            //this will also update the camera state (frustum...)
                            SceneCameraRenderer.UpdateCameraToRenderView(context, context.RenderView, camera);

                            CollectView(context);

                            LightShafts?.Collect(context);
                        }
                    }

                    camera.ViewMatrix = prevViewMatrix;
                    camera.ProjectionMatrix = prevProjMatrix;

                    PostEffects?.Collect(context);
                }
                else
                {
                    //write params to view
                    SceneCameraRenderer.UpdateCameraToRenderView(context, context.RenderView, camera);

                    CollectView(context);

                    LightShafts?.Collect(context);

                    PostEffects?.Collect(context);
                }

                // Set depth format for shadow map render stages
                // TODO: This format should be acquired from the ShadowMapRenderer instead of being fixed here
                foreach (var shadowMapRenderStage in ShadowMapRenderStages)
                {
                    if (shadowMapRenderStage != null)
                        shadowMapRenderStage.Output = new RenderOutputDescription(PixelFormat.None, PixelFormat.D32_Float);
                }
            }

            PostEffects?.Collect(context);
        }

        protected static PixelFormat ComputeNonMSAADepthFormat(PixelFormat format)
        {
            PixelFormat result;

            switch (format)
            {
                case PixelFormat.R16_Float:
                case PixelFormat.R16_Typeless:
                case PixelFormat.D16_UNorm:
                    result = PixelFormat.R16_Float;
                    break;
                case PixelFormat.R32_Float:
                case PixelFormat.R32_Typeless:
                case PixelFormat.D32_Float:
                    result = PixelFormat.R32_Float;
                    break;

                // Note: for those formats we lose stencil buffer information during MSAA -> non-MSAA conversion
                case PixelFormat.R24G8_Typeless:
                case PixelFormat.D24_UNorm_S8_UInt:
                case PixelFormat.R24_UNorm_X8_Typeless:
                    result = PixelFormat.R32_Float;
                    break;
                case PixelFormat.R32G8X24_Typeless:
                case PixelFormat.D32_Float_S8X24_UInt:
                case PixelFormat.R32_Float_X8X24_Typeless:
                    result = PixelFormat.R32_Float;
                    break;

                default:
                    throw new NotSupportedException($"Unsupported depth format [{format}]");
            }

            return result;
        }

        /// <summary>
        /// Copies <paramref name="input"/> into <paramref name="output"/>. When <paramref name="output"/> is a texture view onto
        /// a specific array slice (e.g. the left/right eye buffer views of a stereoscopic swap chain, which are both views into the
        /// same underlying backbuffer resource), <see cref="CommandList.Copy(GraphicsResource, GraphicsResource)"/> cannot be used
        /// since it always operates on subresource 0 of the parent resource, ignoring the view's ArraySlice. In that case we use
        /// <see cref="CommandList.CopyRegion"/> targeting the correct subresource instead.
        /// </summary>
        private static void CopyToViewOutputTarget(RenderDrawContext drawContext, Texture input, Texture output)
        {
            if (output.ArraySize > 1)
            {
                var subResourceIndex = output.GetSubResourceIndex(output.ArraySlice, output.MipLevel);
                drawContext.CommandList.CopyRegion(input, 0, null, output, subResourceIndex);
            }
            else
            {
                drawContext.CommandList.Copy(input, output);
            }
        }

        /// <summary>
        /// Resolves the MSAA textures. Converts MSAA currentRenderTargets and currentDepthStencil into currentRenderTargetsNonMSAA and currentDepthStencilNonMSAA.
        /// </summary>
        /// <param name="drawContext">The draw context.</param>
        private void ResolveMSAA(RenderDrawContext drawContext)
        {
            // Resolve render targets
            CollectionsMarshal.SetCount(currentRenderTargetsNonMSAA, currentRenderTargets.Count);
            for (int index = 0; index < currentRenderTargets.Count; index++)
            {
                var input = currentRenderTargets[index];

                var outputDescription = TextureDescription.New2D(input.ViewWidth, input.ViewHeight, 1, input.Format, TextureFlags.ShaderResource | TextureFlags.RenderTarget);
                var output = PushScopedResource(drawContext.GraphicsContext.Allocator.GetTemporaryTexture2D(outputDescription));

                currentRenderTargetsNonMSAA[index] = output;
                MSAAResolver.Resolve(drawContext, input, output);
            }

            // Resolve depth buffer, unless the depth resolved to be sampled is still current
            currentDepthStencilNonMSAA = viewDepthStencil;
            if (!msaaResolvedDepthIsCurrent)
                MSAAResolver.Resolve(drawContext, currentDepthStencil, currentDepthStencilNonMSAA);
        }

        protected virtual void DrawView(RenderContext context, RenderDrawContext drawContext, int eyeIndex, int eyeCount, bool renderPostFX = true)
        {
            var renderSystem = context.RenderSystem;

            msaaDepthResolved = false;
            msaaResolvedDepthIsCurrent = false;

            PrepareVRConstantBuffer(context, eyeIndex, eyeCount);

            // Z Prepass
            var lightProbes = LightProbes && GBufferRenderStage != null;
            if (lightProbes)
            {
                // Note: Baking lightprobe before GBuffer prepass because we are updating some cbuffer parameters needed by Opaque pass that GBuffer pass might upload early
                PrepareLightprobeConstantBuffer(context);

                // TODO: Temporarily using ShadowMap shader
                using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.GBuffer))
                using (drawContext.PushRenderTargetsAndRestore())
                {
                    drawContext.CommandList.SetRenderTarget(drawContext.CommandList.DepthStencilBuffer, null);

                    // Draw [main view | z-prepass stage]
                    renderSystem.Draw(drawContext, context.RenderView, GBufferRenderStage);
                }

                // Bake lightprobes against Z-buffer
                BakeLightProbes(context, drawContext);
            }

            using (drawContext.PushRenderTargetsAndRestore())
            {
                // Draw [main view | main stage]
                if (OpaqueRenderStage != null)
                {
                    using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.Opaque))
                    {
                        renderSystem.Draw(drawContext, context.RenderView, OpaqueRenderStage);
                    }
                }

                Texture depthStencilSRV = null;

                // Draw [main view | subsurface scattering post process]
                if (SubsurfaceScatteringBlurEffect != null)
                {
                    var materialIndex = OpaqueRenderStage?.OutputValidator.Find<MaterialIndexTargetSemantic>() ?? -1;
                    if (materialIndex != -1)
                    {
                        using (drawContext.PushRenderTargetsAndRestore())
                        {
                            depthStencilSRV = ResolveDepthAsSRV(drawContext);

                            var renderTarget = drawContext.CommandList.RenderTargets[0];
                            var materialIndexRenderTarget = drawContext.CommandList.RenderTargets[materialIndex];

                            SubsurfaceScatteringBlurEffect.Draw(drawContext, renderTarget, materialIndexRenderTarget, depthStencilSRV, renderTarget);
                        }
                    }
                }

                // Draw [main view | transparent stage]
                if (TransparentRenderStage != null)
                {
                    // Some transparent shaders will require the depth as a shader resource - resolve it only once and set it here
                    using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.Transparent))
                    using (drawContext.PushRenderTargetsAndRestore())
                    {
                        if (depthStencilSRV == null)
                            depthStencilSRV = ResolveDepthAsSRV(drawContext);

                        var renderTargetSRV = ResolveRenderTargetAsSRV(drawContext);

                        SetTransparentStageRenderTargets(drawContext);

                        // A writable depth view is bound when the device has no read-only depth views, or after subsurface scattering
                        var transparentDepth = drawContext.CommandList.DepthStencilBuffer;
                        if (transparentDepth != null && !transparentDepth.IsDepthStencilReadOnly)
                            msaaResolvedDepthIsCurrent = false;

                        renderSystem.Draw(drawContext, context.RenderView, TransparentRenderStage);

                        Context.Allocator.ReleaseReference(renderTargetSRV);
                    }
                }

                var colorTargetIndex = OpaqueRenderStage?.OutputValidator.Find(typeof(ColorTargetSemantic)) ?? -1;
                if (colorTargetIndex == -1)
                    return;

                var renderTargets = currentRenderTargets;
                var depthStencil = currentDepthStencil;
                if (renderPostFX)
                {
                    // Resolve MSAA targets
                    if (drawMultisampleCount != MultisampleCount.None)
                    {
                        using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.MsaaResolve))
                        {
                            ResolveMSAA(drawContext);
                        }

                        renderTargets = currentRenderTargetsNonMSAA;
                        depthStencil = currentDepthStencilNonMSAA;
                    } 
                }

                // Shafts if we have them
                if (LightShafts != null)
                {
                    using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.LightShafts))
                    {
                        LightShafts.Draw(drawContext, depthStencil, renderTargets[colorTargetIndex]);
                    }
                }

                if (renderPostFX)
                {
                    if (PostEffects != null)
                    {
                        // Run post effects
                        // Note: OpaqueRenderStage can't be null otherwise colorTargetIndex would be -1
                        PostEffects.Draw(drawContext, OpaqueRenderStage.OutputValidator, CollectionsMarshal.AsSpan(renderTargets), depthStencil, viewOutputTarget);
                    }
                    else
                    {
                        if (drawMultisampleCount != MultisampleCount.None)
                        {
                            using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.MsaaResolve))
                            {
                                CopyToViewOutputTarget(drawContext, renderTargets[colorTargetIndex], viewOutputTarget);
                            }
                        }
                    } 
                }

                // Free the depth texture since we won't need it anymore
                if (depthStencilSRV != null && !msaaDepthResolved)
                {
                    drawContext.Resolver.ReleaseDepthStenctilAsShaderResource(depthStencilSRV);
                }
            }
        }

        protected virtual void DrawPostFXOnly(RenderContext context, RenderDrawContext drawContext)
        {
            msaaDepthResolved = false;
            msaaResolvedDepthIsCurrent = false;

            using (drawContext.PushRenderTargetsAndRestore())
            {
                var colorTargetIndex = OpaqueRenderStage?.OutputValidator.Find(typeof(ColorTargetSemantic)) ?? -1;
                if (colorTargetIndex == -1)
                    return;

                // Resolve MSAA targets
                var renderTargets = currentRenderTargets;
                var depthStencil = currentDepthStencil;
                if (drawMultisampleCount != MultisampleCount.None)
                {
                    using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.MsaaResolve))
                    {
                        ResolveMSAA(drawContext);
                    }

                    renderTargets = currentRenderTargetsNonMSAA;
                    depthStencil = currentDepthStencilNonMSAA;
                }

                if (PostEffects != null)
                {
                    // Run post effects
                    // Note: OpaqueRenderStage can't be null otherwise colorTargetIndex would be -1
                    PostEffects.Draw(drawContext, OpaqueRenderStage.OutputValidator, CollectionsMarshal.AsSpan(renderTargets), depthStencil, viewOutputTarget);
                }
                else
                {
                    if (drawMultisampleCount != MultisampleCount.None)
                    {
                        using (drawContext.QueryManager.BeginProfile(Color.Green, CompositingProfilingKeys.MsaaResolve))
                        {
                            CopyToViewOutputTarget(drawContext, renderTargets[colorTargetIndex], viewOutputTarget);
                        }
                    }
                }
            }
        }

        protected override void DrawCore(RenderContext context, RenderDrawContext drawContext)
        {
            using var _ = Profiler.Begin(DrawCoreKey);

            var viewport = drawContext.CommandList.Viewport;

            if (ViewportSettings?.ViewportRenderInfo != null)
                ViewportSettings.ViewportRenderInfo.RenderTargetSize = viewport.Size;

            // A shared renderer collects all its views before drawing any, so the drawn view's values come from its own stage output.
            // Viewports draw with the stages of their first view: the main view collects none in that case.
            var drawsViewports = VRSettings is not { Enabled: true, VRDevice.CanInitialize: true } && ViewportSettings.Enabled && ViewportSettings.Views?.Count > 0;
            var drawnView = drawsViewports ? ViewportSettings.Views[0].View : context.RenderView;
            if (OpaqueRenderStage != null)
            {
                var output = drawnView.GetRenderStageOutput(OpaqueRenderStage);
                drawMultisampleCount = output.MultisampleCount;
                drawDepthStencilFormat = output.DepthStencilFormat == PixelFormat.None ? DepthBufferFormat : output.DepthStencilFormat;
            }
            else
            {
                drawMultisampleCount = MultisampleCount.None;
                drawDepthStencilFormat = DepthBufferFormat;
            }

            using (drawContext.PushRenderTargetsAndRestore())
            {
                // Render Shadow maps
                shadowMapRenderer?.Draw(drawContext);

                var vrSettings = this.VRSettings;
                if (vrSystem != null && vrSettings != null)
                    vrSystem.Visible = vrSettings.Enabled;

                if (vrSettings != null && vrSettings.Enabled && vrSettings.VRDevice != null && vrSettings.VRDevice.CanInitialize)
                {
                    var isFullViewport = (int)viewport.X == 0 && (int)viewport.Y == 0
                                         && (int)viewport.Width == drawContext.CommandList.RenderTarget.ViewWidth
                                         && (int)viewport.Height == drawContext.CommandList.RenderTarget.ViewHeight;
                    if (!isFullViewport)
                        return;

                    var hasPostEffects = PostEffects != null; // When we have post effect we need to bind a different framebuffer for each view to be sure effects impinge on the other view.

                    // StereoscopicSwapChainGraphicsPresenter is the only presenter making use of left/right eye buffer.
                    // LeftEyeBuffer/RightEyeBuffer are texture views into the very same physical swap chain resource
                    // as the backbuffer (see StereoscopicSwapChainGraphicsPresenter.UpdateStereoEyeBuffers) - Present()
                    // shows both slices natively in 3D. There is no separate merged/mirror surface in that case, so we
                    // must not allocate or copy into one - each eye renders straight into its own final buffer.
                    var graphicsPresenter = drawContext.GraphicsDevice.Presenter;
                    bool isStereoscopic = graphicsPresenter.LeftEyeBuffer != null;

                    Texture vrFullSurface = null;
                    using (drawContext.PushRenderTargetsAndRestore())
                    {
                        if (!isStereoscopic)
                        {
                            var currentRenderTarget = drawContext.CommandList.RenderTarget;
                            var vrFullFrameSize = vrSettings.VRDevice.ActualRenderFrameSize;
                            var desiredRenderTargetSize = !hasPostEffects ? vrFullFrameSize : new Size2(vrFullFrameSize.Width / 2, vrFullFrameSize.Height);
                            if (hasPostEffects || desiredRenderTargetSize.Width != currentRenderTarget.Width || desiredRenderTargetSize.Height != currentRenderTarget.Height)
                                drawContext.CommandList.SetRenderTargets([]); // force to create and bind a new render target

                            PrepareRenderTargets(drawContext, desiredRenderTargetSize);

                            //prepare the final VR target
                            vrFullSurface = viewOutputTarget;
                            if (hasPostEffects)
                            {
                                var frameSize = vrSettings.VRDevice.ActualRenderFrameSize;
                                var renderTargetDescription = TextureDescription.New2D(frameSize.Width, frameSize.Height, 1, PixelFormat.R8G8B8A8_UNorm_SRgb, TextureFlags.ShaderResource | TextureFlags.RenderTarget);
                                vrFullSurface = PushScopedResource(drawContext.GraphicsContext.Allocator.GetTemporaryTexture2D(renderTargetDescription));
                            }
                        }

                        //draw per eye
                        using (context.SaveViewportAndRestore())
                        using (drawContext.PushRenderTargetsAndRestore())
                        {
                            ViewCount = 2;

                            for (var i = 0; i < 2; i++)
                            {
                                Texture stereoEyeBuffer = null;
                                if (isStereoscopic)
                                {
                                    stereoEyeBuffer = i == 0 ? graphicsPresenter.LeftEyeBuffer : graphicsPresenter.RightEyeBuffer;

                                    // Allocate (MSAA-aware) intermediate targets sized to this eye's buffer so the normal
                                    // resolve pipeline in DrawView can run, then write/copy the final image straight into it.
                                    var eyeDepthStencilDescription = TextureDescription.New2D(stereoEyeBuffer.Width, stereoEyeBuffer.Height, 1, drawDepthStencilFormat, TextureFlags.ShaderResource | TextureFlags.DepthStencil);
                                    var eyeDepthStencil = PushScopedResource(drawContext.GraphicsContext.Allocator.GetTemporaryTexture2D(eyeDepthStencilDescription));

                                    PrepareRenderTargets(drawContext, stereoEyeBuffer, eyeDepthStencil);
                                    viewOutputTarget = stereoEyeBuffer;
                                    viewDepthStencil = eyeDepthStencil;
                                }

                                drawContext.CommandList.SetRenderTargets(currentDepthStencil, CollectionsMarshal.AsSpan(currentRenderTargets));

                                if (!hasPostEffects && !isStereoscopic) // need to change the viewport between each eye
                                {
                                    var frameSize = vrSettings.VRDevice.ActualRenderFrameSize;
                                    drawContext.CommandList.SetViewport(new Viewport(i * frameSize.Width / 2, 0, frameSize.Width / 2, frameSize.Height));
                                }
                                else if (isStereoscopic) // each eye has its own full-size target, so always use the full viewport
                                {
                                    drawContext.CommandList.SetViewport(new Viewport(0, 0, stereoEyeBuffer.Width, stereoEyeBuffer.Height));
                                }
                                else if (i == 0) // the viewport is the same for both eyes so we set it only once
                                {
                                    drawContext.CommandList.SetViewport(new Viewport(0.0f, 0.0f, vrSettings.VRDevice.ActualRenderFrameSize.Width / 2.0f, vrSettings.VRDevice.ActualRenderFrameSize.Height));
                                }

                                using (context.PushRenderViewAndRestore(vrSettings.RenderViews[i]))
                                {
                                    // Clear render target and depth stencil
                                    if (hasPostEffects || isStereoscopic || i == 0) // need to clear for each eye in the case we have two different render targets
                                        Clear?.Draw(drawContext);

                                    ViewIndex = i;

                                    DrawView(context, drawContext, i, 2);

                                    if (hasPostEffects && !isStereoscopic) // copy the rendered view into the vr full view framebuffer (used for mirroring/overlays)
                                        drawContext.CommandList.CopyRegion(viewOutputTarget, 0, null, vrFullSurface, 0, vrSettings.VRDevice.ActualRenderFrameSize.Width / 2 * i);
                                }
                            }

                            if (vrSettings.VRDevice.SupportsOverlays)
                            {
                                foreach (var overlay in vrSettings.Overlays)
                                {
                                    if (overlay != null && overlay.Texture != null)
                                    {
                                        overlay.Overlay.UpdateSurface(drawContext.CommandList, overlay.Texture);
                                    }
                                }
                            }

                            if (vrFullSurface != null)
                                vrSettings.VRDevice.Commit(drawContext.CommandList, vrFullSurface);
                        }
                    }

                    // Draw the mirror to the output. Without post effects, a frame of the output's size was drawn into the output itself
                    if (vrSettings.CopyMirror && !isStereoscopic && vrFullSurface != drawContext.CommandList.RenderTarget)
                    {
                        CopyOrScaleTexture(drawContext, vrFullSurface, drawContext.CommandList.RenderTarget, vrSettings.MirrorScaler);
                    }
                }
                else if (ViewportSettings.Enabled)
                {
                    if (ViewportSettings.Views?.Count > 0)
                    {
                        using (drawContext.PushRenderTargetsAndRestore())
                        {
                            PrepareRenderTargets(drawContext, new Size2((int)viewport.Width, (int)viewport.Height));

                            ViewCount = ViewportSettings.Views.Count;
                            drawContext.CommandList.SetRenderTargets(currentDepthStencil, CollectionsMarshal.AsSpan(currentRenderTargets));

                            Clear?.Draw(drawContext);

                            for (var i = 0; i < ViewCount; i++)
                            {
                                var currentView = ViewportSettings.Views[i];

                                using (context.PushRenderViewAndRestore(currentView.View))
                                using (context.SaveViewportAndRestore())
                                {
                                    context.ViewportState = currentViewportState;
                                    context.ViewportState.Viewport0 = Unsafe.As<ViewportF, Viewport>(ref currentView.Viewport);
                                    drawContext.CommandList.SetViewport(context.ViewportState.Viewport0);

                                    ViewIndex = i;

                                    shadowMapRenderer?.Draw(drawContext);
                                    DrawView(context, drawContext, i, ViewCount, renderPostFX: false);
                                    currentView.Renderer?.Draw(drawContext);
                                }
                            }

                            DrawPostFXOnly(context, drawContext);
                        }
                    }
                }
                else
                {
                    PrepareRenderTargets(drawContext, new Size2((int)viewport.Width, (int)viewport.Height));

                    ViewCount = 1;
                    ViewIndex = 0;

                    //var sssMaterialIndexRenderTarget = GenerateSSSMaterialIndexRenderTarget(context, viewport);

                    using (drawContext.PushRenderTargetsAndRestore())
                    {
                        drawContext.CommandList.SetRenderTargets(currentDepthStencil, CollectionsMarshal.AsSpan(currentRenderTargets));

                        // Clear render target and depth stencil
                        Clear?.Draw(drawContext);

                        DrawView(context, drawContext, 0, 1);
                    }
                }
            }

            // Clear intermediate results
            currentRenderTargets.Clear();
            currentRenderTargetsNonMSAA.Clear();
            currentDepthStencil = null;
            currentDepthStencilNonMSAA = null;
        }

        private void CopyOrScaleTexture(RenderDrawContext drawContext, Texture input, Texture output, ImageScaler mirrorScaler)
        {
            if (input.Size != output.Size)
            {
                mirrorScaler.SetInput(0, input);
                mirrorScaler.SetOutput(output);
                mirrorScaler.Draw(drawContext);
            }
            else
            {
                drawContext.CommandList.Copy(input, output);
            }
        }

        private Texture ResolveDepthAsSRV(RenderDrawContext context)
        {
            if (!BindDepthAsResourceDuringTransparentRendering)
                return null;

            var commandList = context.CommandList;

            var depthStencil = commandList.DepthStencilBuffer;
            Texture depthStencilSRV;
            if (depthStencil.IsMultiSampled)
            {
                // The shaders declare a single-sample Texture2D: sample the resolved depth, depth-test against the multisampled one
                depthStencilSRV = viewDepthStencil;
                using (context.PushRenderTargetsAndRestore())
                {
                    MSAAResolver.Resolve(context, depthStencil, depthStencilSRV);
                }

                commandList.ResourceBarrierTransition(depthStencilSRV, BarrierLayout.ShaderResource);
                commandList.ResourceBarrierTransition(depthStencil, BarrierLayout.DepthStencilWrite);
                msaaDepthResolved = true;
                msaaResolvedDepthIsCurrent = true;
            }
            else
            {
                depthStencilSRV = context.Resolver.ResolveDepthStencil(depthStencil);
            }

            var renderView = context.RenderContext.RenderView;

            foreach (var renderFeature in context.RenderContext.RenderSystem.RenderFeatures)
            {
                if (renderFeature is RootRenderFeature rootRenderFeature)
                {
                    rootRenderFeature.BindPerViewShaderResource("Depth", renderView, depthStencilSRV);
                }
            }

            commandList.SetRenderTargets(depthStencilView: null, commandList.RenderTargets);

            var depthStencilROCached = context.Resolver.GetDepthStencilAsRenderTarget(depthStencil, this.depthStencilROCached);
            if (depthStencilROCached != this.depthStencilROCached)
            {
                // Dispose cached view
                this.depthStencilROCached?.Dispose();
                this.depthStencilROCached = depthStencilROCached;
            }

            // Move the depth buffer to the read-only layout so it can be depth-tested and sampled
            // at the same time (no transition on the copy fallback, where the writable view stays bound)
            if (depthStencilROCached.IsDepthStencilReadOnly)
                commandList.ResourceBarrierTransition(depthStencil, BarrierLayout.DepthStencilRead);

            commandList.SetRenderTargets(depthStencilROCached, commandList.RenderTargets);

            return depthStencilSRV;
        }

        // Binds only as many targets as the transparent stage outputs; extra opaque MRT targets left bound by
        // post-effects (e.g. SSLR) would exceed its render pass' attachment count and lose the device (#3251).
        internal void SetTransparentStageRenderTargets(RenderDrawContext drawContext)
        {
            if (TransparentRenderStage == null)
                return;

            var commandList = drawContext.CommandList;
            var declaredCount = TransparentRenderStage.Output.RenderTargetCount;
            if (declaredCount >= 1 && commandList.RenderTargetCount > declaredCount)
                commandList.SetRenderTargets(commandList.DepthStencilBuffer, commandList.RenderTargets.Slice(0, declaredCount));
        }

        private Texture ResolveRenderTargetAsSRV(RenderDrawContext drawContext)
        {
            if (!BindOpaqueAsResourceDuringTransparentRendering)
                return null;

            // Create temporary texture and blit active render target to it
            var renderTarget = drawContext.CommandList.RenderTargets[0];
            var renderTargetTexture = Context.Allocator.GetTemporaryTexture2D(renderTarget.Description);

            drawContext.CommandList.Copy(renderTarget, renderTargetTexture);

            // Bind texture as srv in PerView.Opaque
            var renderView = drawContext.RenderContext.RenderView;
            foreach (var renderFeature in drawContext.RenderContext.RenderSystem.RenderFeatures)
            {
                if (renderFeature is RootRenderFeature rootRenderFeature)
                {
                    rootRenderFeature.BindPerViewShaderResource("Opaque", renderView, renderTargetTexture);
                }
            }

            return renderTargetTexture;
        }

        private void PrepareRenderTargets(RenderDrawContext drawContext, Texture outputRenderTarget, Texture outputDepthStencil)
        {
            if (OpaqueRenderStage == null)
                return;

            var renderTargets = OpaqueRenderStage.OutputValidator.RenderTargets;

            CollectionsMarshal.SetCount(currentRenderTargets, renderTargets.Count);

            for (int index = 0; index < renderTargets.Count; index++)
            {
                if (renderTargets[index].Semantic is ColorTargetSemantic && PostEffects == null && drawMultisampleCount == MultisampleCount.None)
                {
                    currentRenderTargets[index] = outputRenderTarget;
                }
                else
                {
                    var description = renderTargets[index];
                    var textureDescription = TextureDescription.New2D(outputRenderTarget.Width, outputRenderTarget.Height, 1, description.Format, TextureFlags.RenderTarget | TextureFlags.ShaderResource, 1, GraphicsResourceUsage.Default, drawMultisampleCount);
                    currentRenderTargets[index] = PushScopedResource(drawContext.GraphicsContext.Allocator.GetTemporaryTexture2D(textureDescription));
                }

                drawContext.CommandList.ResourceBarrierTransition(currentRenderTargets[index], BarrierLayout.RenderTarget);
            }

            // Prepare depth buffer
            if (drawMultisampleCount == MultisampleCount.None)
            {
                currentDepthStencil = outputDepthStencil;
            }
            else
            {
                var description = outputDepthStencil.Description;
                var textureDescription = TextureDescription.New2D(description.Width, description.Height, 1, description.Format, TextureFlags.DepthStencil | TextureFlags.ShaderResource, 1, GraphicsResourceUsage.Default, drawMultisampleCount);
                currentDepthStencil = PushScopedResource(drawContext.GraphicsContext.Allocator.GetTemporaryTexture2D(textureDescription));
            }
            drawContext.CommandList.ResourceBarrierTransition(currentDepthStencil, BarrierLayout.DepthStencilWrite);
        }

        /// <summary>
        /// Prepares targets per frame, caching and handling MSAA etc.
        /// </summary>
        /// <param name="drawContext">The current draw context</param>
        /// <param name="renderTargetsSize">The render target size</param>
        protected virtual void PrepareRenderTargets(RenderDrawContext drawContext, Size2 renderTargetsSize)
        {
            viewOutputTarget = drawContext.CommandList.RenderTarget;
            if (drawContext.CommandList.RenderTargetCount == 0)
                viewOutputTarget = null;
            viewDepthStencil = drawContext.CommandList.DepthStencilBuffer;

            // Create output if needed
            if (viewOutputTarget == null || viewOutputTarget.MultisampleCount != MultisampleCount.None)
            {
                viewOutputTarget = PushScopedResource(drawContext.GraphicsContext.Allocator.GetTemporaryTexture2D(
                    TextureDescription.New2D(renderTargetsSize.Width, renderTargetsSize.Height, 1, PixelFormat.R8G8B8A8_UNorm_SRgb,
                        TextureFlags.ShaderResource | TextureFlags.RenderTarget)));
            }

            // Create depth if needed
            if (viewDepthStencil == null || viewDepthStencil.MultisampleCount != MultisampleCount.None)
            {
                viewDepthStencil = PushScopedResource(drawContext.GraphicsContext.Allocator.GetTemporaryTexture2D(
                    TextureDescription.New2D(renderTargetsSize.Width, renderTargetsSize.Height, 1, drawDepthStencilFormat,
                        TextureFlags.ShaderResource | TextureFlags.DepthStencil)));
            }

            PrepareRenderTargets(drawContext, viewOutputTarget, viewDepthStencil);
        }

        protected override void Destroy()
        {
            PostEffects?.Dispose();
            depthStencilROCached?.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PerViewVR
        {
            public int EyeIndex;
            public int EyeCount;
        }

        private unsafe void PrepareVRConstantBuffer(RenderContext context, int eyeIndex, int eyeCount)
        {
            foreach (var renderFeature in context.RenderSystem.RenderFeatures)
            {
                if (!(renderFeature is RootEffectRenderFeature))
                    continue;

                var renderView = context.RenderView;
                var logicalKey = ((RootEffectRenderFeature)renderFeature).CreateViewLogicalGroup("GlobalVR");
                var viewFeature = renderView.Features[renderFeature.Index];

                foreach (var viewLayout in viewFeature.Layouts)
                {
                    var resourceGroup = viewLayout.Entries[renderView.Index].Resources;

                    var logicalGroup = viewLayout.GetLogicalGroup(logicalKey);
                    if (logicalGroup.Hash == ObjectId.Empty)
                        continue;

                    var mappedCB = (PerViewVR*)(resourceGroup.ConstantBuffer.Data + logicalGroup.ConstantBufferOffset);
                    mappedCB->EyeIndex = eyeIndex;
                    mappedCB->EyeCount = eyeCount;
                }
            }
        }
    }
}
