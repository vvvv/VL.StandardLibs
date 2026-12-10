using System.Runtime.Versioning;
using NUnit.Framework;
using VL.Skia.Egl;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;

namespace VL.Stride.Runtime.Tests;

/// <summary>The info queue of a debug device, as vvvv's stats read it (<see cref="D3D11Diagnostics"/>).</summary>
[SupportedOSPlatform("windows6.1")]
public unsafe class D3D11DiagnosticsTests
{
    [Test]
    public void TheDebugLayerKeepsAllErrorsOfAPatchAndNothingElse()
    {
        ID3D11Device* device = null;
        ID3D11DeviceContext* context = null;
        PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, default, D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_DEBUG, null, 0, 7, &device, null, &context);
        if (device is null)
            Assert.Ignore("No D3D11 debug layer: the Windows optional feature \"Graphics Tools\"");
        ID3D11InfoQueue* queue = null;
        try
        {
            D3D11Diagnostics.KeepDebugMessages((nint)device);
            device->QueryInterface(out queue).ThrowOnFailure();

            // More errors than the queue keeps by default (1024, it drops the oldest), among the info a debug device reports all the time
            for (var i = 0; i < 1500; i++)
            {
                queue->AddApplicationMessage(D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_INFO, "an object was created");
                queue->AddApplicationMessage(D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_ERROR, $"error {i}");
            }
            Assert.That(queue->GetNumStoredMessages(), Is.EqualTo(1500));

            var report = D3D11Diagnostics.ReportDebugLayer((nint)device)!;

            Assert.That(report.Errors, Has.Count.EqualTo(1500));
            Assert.That(report.Errors[0], Is.EqualTo("error 0"));
            // The live objects are reported as warnings and info: the queue takes them while it reports them
            Assert.That(report.LiveObjects, Is.Not.Empty);
        }
        finally
        {
            if (queue != null)
                queue->Release();
            context->Release();
            device->Release();
        }
    }
}
